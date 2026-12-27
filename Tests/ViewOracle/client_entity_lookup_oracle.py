"""Unchanged retail numeric client lookup with real VM readers; no hooks or patches.

The helper's name scan and duplicate-error branches remain disassembly-backed
managed fixture coverage; this oracle does not fabricate the OS string lock.
"""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    centities = image.alloc(0x188000)
    image.w32(0x1140878, centities)
    vm = 0x2e1a5d0 + 0x42a8
    stack = image.alloc(2048 * 8)
    server_before = image.read(0x2e1a5d0, 0x42a8)
    rows = []
    for number in list(range(0, 1792, 29)) + [1023, 1024, 1791]:
        image.w32(stack + 8, 7); image.w32(stack + 12, number)
        image.w32(stack + 16, 7); image.w32(stack + 20, 0)
        image.w32(vm + 4, stack + 2047 * 8)
        image.w32(vm + 0x10, stack + 16)
        image.w32(vm + 0x18, 0); image.w32(vm + 0x1c, 2)
        image.call(0x6b8c50)
        assert image.r32(vm + 0x18) == 1
        result = image.r32(vm + 0x10)
        assert image.r32(result) == 0
        rows.append(dict(number=number, returnType=0))
    assert image.read(0x2e1a5d0, 0x42a8) == server_before
    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_entity_lookup.json')
    with open(target, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], serverVmUntouched=True, cases=rows), out, indent=2)
    print(f'{len(rows)} unchanged inactive client lookup transactions PASS; no hooks or patches; server VM untouched')


if __name__ == '__main__':
    run()
