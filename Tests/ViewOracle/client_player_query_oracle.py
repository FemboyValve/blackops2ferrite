"""Unchanged client query wrappers with real VM accessors; no hooks or patches.

Entity allocation and team string internment remain managed integration gates;
this oracle covers their inactive undefined branches and actual scalar readers.
"""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    cg = image.alloc(0x82000)
    image.w32(0x113f18c, cg)
    vm = 0x2e1a5d0 + 0x42a8
    stack = image.alloc(2048 * 8)
    server_before = image.read(0x2e1a5d0, 0x42a8)
    rows = []

    def call(address, arguments=(), native_args=()):
        for index, value in enumerate(reversed(arguments), 1):
            image.w32(stack + index * 8, 7)
            image.w32(stack + index * 8 + 4, value)
        image.w32(vm + 4, stack + 2047 * 8)
        image.w32(vm + 0x10, stack + len(arguments) * 8)
        image.w32(vm + 0x18, 0)
        image.w32(vm + 0x1c, len(arguments))
        image.call(address, native_args)
        assert image.r32(vm + 0x18) == 1
        result = image.r32(vm + 0x10)
        return dict(address=address, arguments=arguments, nativeArgs=native_args,
                    type=image.r32(result), bits=image.r32(result + 4))

    image.w32(0x11c7840, 0)
    for address in (0x485090, 0x4c7ae0, 0x66c470):
        row = call(address, (0,))
        assert row['type'] == 0
        rows.append(row)
    row = call(0x7c0fb0)
    assert row['type'] == 7 and row['bits'] == 1
    rows.append(row)
    image.w32(cg, 5)
    for number in (0, 7, 17, 1023):
        image.w32(cg + 0x4ac90, number)
        row = call(0x7c2fe0, native_args=(5, 0))
        assert row['type'] == 7 and row['bits'] == number
        rows.append(row)
    for value in (0, 1, 17, 0xffffffff):
        image.w32(cg + 0x69928, value)
        row = call(0x7cbc70, (0,), (5, 0))
        assert row['type'] == 7 and row['bits'] == value
        rows.append(row)
    assert image.read(0x2e1a5d0, 0x42a8) == server_before
    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_player_query.json')
    with open(target, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], serverVmUntouched=True, cases=rows), out, indent=2)
    print(f'{len(rows)} unchanged client query VM transactions PASS; server VM untouched; no hooks or patches')


if __name__ == '__main__':
    run()
