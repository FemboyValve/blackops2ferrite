"""Full original reverb transactions: no patched instructions/callee hooks.

Compressed payloads retain every state, authored-parameter, delay-line and six-bus
byte. Only the four source surround channels are processing outputs.
"""
import argparse
import base64
import hashlib
import json
import struct
import zlib
from pathlib import Path
from t6mp_image import T6mpImage


def packed(data):
    return base64.b64encode(zlib.compress(data, 9)).decode('ascii')


def run_case(kind, matrix):
    image = T6mpImage()
    state = image.alloc(0x260)
    line = image.alloc(4 * 0x8000 * 4)
    params = image.alloc(112)
    bus = image.alloc(6 * 256 * 4)
    for i in range(6):
        image.wf(bus + i * 1024, *[((n * 7 + i * 13) % 71 - 35) / 128 for n in range(256)])
    if kind == 'init':
        image.write(state, b'\x35' * 0x260)
        image.write(line, b'\x53' * (4 * 0x8000 * 4))
        fn, args = 0x51deb0, [state, line]
    else:
        image.call(0x51deb0, [state, line], limit=50_000_000)
        image.write(params, image.read(state + 352, 112))
        image.wf(params + 4, .5)
        image.wf(params + 8, .7, .8, 1.2, .9)
        image.wf(params + 40, .6, .2, .3, .15, .25)
        image.wf(params + 60, .4, .5, .6, .7, .1, 1.1, .8, .6)
        image.w32(params + 96, matrix)
        image.wf(params + 100, .15)
        # Seed the entire line and a wrapping head; test genuine delayed reads.
        image.wf(line, *[((i * 13 % 113) - 56) / 1024 for i in range(131072)])
        image.w32(state + 592, 0x7fc0)
        fn, args = 0x5a9a50, [params, state, line, 256, bus, bus + 1024, bus + 4096, bus + 5120]
    addresses = {'state': (state, 0x260), 'line': (line, 4 * 0x8000 * 4),
                 'params': (params, 112), 'bus': (bus, 6 * 256 * 4)}
    before = {n: packed(image.read(a, size)) for n, (a, size) in addresses.items()}
    image.call(fn, args, limit=80_000_000)
    after = {n: packed(image.read(a, size)) for n, (a, size) in addresses.items()}
    return {'kind': kind, 'matrix': matrix, 'address': hex(fn), 'before': before, 'after': after}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', required=True)
    args = parser.parse_args()
    cases = [run_case('init', 0), run_case('frame', 0), run_case('frame', 1)]
    image = T6mpImage()
    Path(args.output).write_text(json.dumps({'source': 'unmodified complete t6mp functions and all math callees; no hooks',
        'imageSha256': hashlib.sha256(image.img).hexdigest(), 'encoding': 'base64(zlib(full original bytes))', 'cases': cases}, indent=2) + '\n', encoding='utf-8')
    print(f'{len(cases)} complete original reverb transactions including 131072-float delay images')


if __name__ == '__main__':
    main()
