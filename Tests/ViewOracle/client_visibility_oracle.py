"""Unchanged client hide/show bodies, including the real dedicated dvar getter."""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    dedicated = image.alloc(0x40)
    image.w32(dedicated + 0x10, 6)
    image.w32(0x2562bc0, dedicated)
    entities = image.alloc(1792 * 0x380)
    image.w32(0x1140878, entities)
    server_before = image.read(0x2e1a5d0, 0x42a8)
    rows = []
    for entity in (0, 7, 1023, 1791):
        address = entities + entity * 0x380
        for flags in (0, 2, 0x20, 0x22, 0xabcdefdf, 0xffffffff):
            # Arbitrary class bits prove that these wrappers do not validate
            # classnum, unlike the independently researched tag methods.
            for function, expected in ((0x5f8e00, flags | 0x20), (0x553f60, flags & ~0x20)):
                image.write(address, bytes((index * 17 + 3) & 255 for index in range(0x380)))
                image.w32(address + 0x1e0, flags)
                before = image.read(address, 0x380)
                image.call(function, (entity | 0x12340000, 0))
                after = image.read(address, 0x380)
                assert image.r32(address + 0x1e0) == expected
                assert before[:0x1e0] == after[:0x1e0] and before[0x1e4:] == after[0x1e4:]
                rows.append(dict(address=function, entity=entity, input=flags, output=expected))
    assert image.read(0x2e1a5d0, 0x42a8) == server_before
    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_visibility.json')
    with open(target, 'w') as output:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], serverVmUntouched=True, cases=rows), output, indent=2)
    print(f'{len(rows)} unchanged client visibility transactions PASS; no hooks or patches')


if __name__ == '__main__':
    run()
