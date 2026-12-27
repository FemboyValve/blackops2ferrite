"""Unchanged client ambient owner and disabled-driver publishers, no hooks."""
import hashlib
import json
import os
import struct
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    cg = image.alloc(0x88000)
    image.w32(0x113f18c, cg)
    image.w32(0x2e3d884, 0)
    server = image.read(0x2e1a5d0, 0x42a8)
    rows = []
    for n in range(35):
        data = bytearray(0xfc)
        data[:3] = bytes((n % 2, (n + 1) % 2, int(n == 4)))
        struct.pack_into('<16H', data, 4, *range(n, n + 16))
        data[0x24:0x34] = bytes(range(16))
        name = f'fixture_{n}'.encode()
        data[0x34:0x34 + len(name)] = name
        struct.pack_into('<I', data, 0x74, n + 1)
        source = image.alloc(0xfc)
        image.write(source, data)
        image.call(0x69e510, (source,))
        count = image.r32(cg + 0x86b48)
        assert count == min(n + 1, 32)
        if n < 32:
            result = image.read(cg + 0x84bc8 + n * 0xfc, 0xfc)
            assert result[:0x78] == data[:0x78]
            rows.append(dict(input=list(data), output=list(result), count=count))
    # Existing identity updates remain accepted after reaching the 32 slot cap.
    data[0] = 1
    struct.pack_into('<I', data, 0x74, 5)
    image.write(source, data)
    image.call(0x69e510, (source,))
    assert image.read(cg + 0x84bc8 + 4 * 0xfc, 3) == data[:3]
    assert image.r32(cg + 0x86b4c) == cg + 0x84bc8 + 4 * 0xfc
    # Genuine source publishers return before touching an invalid string or
    # command journal with the driver uninitialized.
    for address, args in ((0x477e70, (2, 0xdead0000, 0, 0x3f800000)),
                          (0x425ae0, (1, 0xdead0000, 0, 0x3f800000, 0)),
                          (0x480df0, (1, 0)),
                          (0x429d30, (1, 0xdead0000, 0xdead0000, 1))):
        image.call(address, args)
    assert image.read(0x2e1a5d0, 0x42a8) == server
    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_audio_context.json')
    with open(target, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], serverVmUntouched=True,
                       ambientCases=rows, disabledPublishers=4), out, indent=2)
    print('36 ambient ownership/cap/update transactions and 4 disabled publishers PASS; no hooks or patches')


if __name__ == '__main__':
    run()
