"""Unchanged paired-client min/max callbacks; no hooks or instruction patches."""
import hashlib
import json
import os
import struct
from unicorn.x86_const import UC_X86_REG_EIP
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    callbacks = struct.unpack('<468I', image.read(0xd621e8, 468 * 4))
    values = [(0, value & 0xffffffff) for value in
              (0, 1, -1, 16777217, 2147483647, -2147483648)]
    values += [(1, word) for word in
               (0, 0x80000000, 0x3f000000, 0xbf000000, 0x7f800000,
                0xff800000, 0x7fc01234, 0xffc04321, 1, 0x80000001)]
    cases = []
    for index in (27, 28):
        arguments = [[left, right] for left in values for right in values]
        arguments += [[value] for value in values]
        arguments += [[(0, 7), (1, 0x80000000), (0, -4 & 0xffffffff),
                       (1, 0x7fc01234), (0, 2)] * 2]
        for inputs in arguments:
            image.reset_heap()
            stack = image.alloc(5044)
            image.w32(stack + 5040, 1)
            image.w32(stack + 80, len(inputs))
            for offset, (kind, value) in enumerate(inputs):
                if kind == 2:
                    text = value.encode('ascii') + b'\0'
                    value = image.alloc(len(text))
                    image.write(value, text)
                image.w32(stack + offset * 8, kind)
                image.w32(stack + offset * 8 + 4, value)
            try:
                image.call(callbacks[index], args=(0, 0, stack))
            except Exception as error:
                raise RuntimeError((index, inputs, hex(image.uc.reg_read(UC_X86_REG_EIP)))) from error
            assert image.r32(stack + 5040) == 1
            assert image.r32(stack + 80) == 1
            cases.append(dict(index=index, inputs=inputs,
                              result=[image.r32(stack), image.r32(stack + 4)],
                              followingType=image.r32(stack + 8)))
    path = os.path.join(os.path.dirname(__file__), 'Data', 'client_legacy_expression_extrema.json')
    with open(path, 'w') as output:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], callbacks={str(i): callbacks[i] for i in (27, 28)},
                       cases=cases), output, indent=2)
    print(f'{len(cases)} unchanged client min/max transactions PASS; no hooks or patches')


if __name__ == '__main__':
    run()
