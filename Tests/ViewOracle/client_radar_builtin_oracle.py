"""Run unchanged client radar wrappers and real parameter readers; no hooks."""
import hashlib
import json
import os
import struct
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    cg = image.alloc(0x82000)
    image.w32(0x113f18c, cg)
    vm = 0x2e1a5d0 + 0x42a8
    stack = image.alloc(2048 * 8)
    server_before = image.read(0x2e1a5d0, 0x42a8)
    rows = []

    def call(address, value_type, payload):
        image.w32(stack + 8, value_type)
        image.w32(stack + 12, payload)
        image.w32(stack + 16, 7)
        image.w32(stack + 20, 0)
        image.w32(vm + 4, stack + 2047 * 8)
        image.w32(vm + 0x10, stack + 16)
        image.w32(vm + 0x18, 0)
        image.w32(vm + 0x1c, 2)
        image.call(address)
        assert image.r32(vm + 0x18) == 0

    for value in (0, 1, -1, -2147483648, 2147483647, 17, -17, 0):
        call(0x7cc220, 7, value)
        observed = image.r32(cg + 0x81e40)
        assert observed == int(value != 0)
        rows.append(dict(address=0x7cc220, input=value, enabled=observed))
    for bits in ((0x40500000, 0xc0900000, 0x44610000),
                 (0x80000000, 0x7f800000, 0x7fc00000),
                 (0xff800000, 0x7fc01234, 0x80000000),
                 (0x00000001, 0x007fffff, 0xffc01234)):
        vector = image.alloc(12)
        image.write(vector, struct.pack('<3I', *bits))
        call(0x7cc280, 4, vector)
        observed = image.rbits(cg + 0x81e44, 2)
        assert observed == list(bits[:2])
        rows.append(dict(address=0x7cc280, inputBits=bits, positionBits=observed))
    assert image.read(0x2e1a5d0, 0x42a8) == server_before
    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_radar_builtin.json')
    with open(target, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], serverVmUntouched=True, cases=rows), out, indent=2)
    print(f'{len(rows)} unchanged client radar VM transactions PASS; server VM untouched; no hooks or patches')


if __name__ == '__main__':
    run()
