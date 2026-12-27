"""Unchanged paired client RPN numeric operator transactions; no hooks/patches."""
import hashlib
import json
import math
import os
import struct
from unicorn import UcError
from unicorn.x86_const import UC_X86_REG_EIP
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    callbacks = struct.unpack('<24I', image.read(0xd621e8, 96))
    rows = []
    unary = {7, 8, 21}
    values = [(0, x & 0xffffffff) for x in (0, 1, -1, 5, -7, 2147483647, -2147483648)]
    values += [(1, struct.unpack('<I', struct.pack('<f', x))[0]) for x in
               (0., -0., 1., -1., 0.5, 1.5, -2.5, 3.25, float('inf'), float('nan'))]
    for opcode in range(2, 24):
        if opcode in (17, 18):
            continue
        for left in values:
            for right in ([None] if opcode in unary else values):
                args = [left] if right is None else [left, right]
                image.reset_heap()
                stack = image.alloc(5044)
                for i, (kind, word) in enumerate(args):
                    image.w32(stack + i * 84, kind)
                    image.w32(stack + i * 84 + 4, word)
                    image.w32(stack + i * 84 + 80, 1)
                image.w32(stack + 5040, len(args))
                try:
                    image.call(callbacks[opcode], args=(0, 0, stack))
                except UcError:
                    if opcode != 4 or image.uc.reg_read(UC_X86_REG_EIP) != 0x8c425b:
                        raise RuntimeError((opcode, args, hex(image.uc.reg_read(UC_X86_REG_EIP))))
                    # Preserve the observed native fault as an expected fault,
                    # rather than excluding floating conversion edge inputs.
                    rows.append(dict(opcode=opcode, inputs=args, fault='IDIV',
                                     faultAddress=image.uc.reg_read(UC_X86_REG_EIP)))
                    image = T6mpImage()
                    continue
                assert image.r32(stack + 5040) == 1
                assert image.r32(stack + 80) == 1
                rows.append(dict(opcode=opcode, inputs=args, result=[image.r32(stack), image.r32(stack + 4)]))
    path = os.path.join(os.path.dirname(__file__), 'Data', 'client_legacy_expression_operators.json')
    with open(path, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], callbacks=callbacks, cases=rows), out, indent=2)
    print(f'{len(rows)} unchanged client RPN operator transactions PASS; no hooks or patches')


if __name__ == '__main__':
    run()
