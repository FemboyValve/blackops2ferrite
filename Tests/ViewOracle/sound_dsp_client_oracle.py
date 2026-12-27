"""Whole original client DSP transactions, including all transitive math callees.

No code patches, imported-library replacements, or callee hooks. Preserve every
parameter/state/scratch/output byte. The SSE2 CRT entry points run in the image.
"""
import argparse
import hashlib
import json
import struct
from pathlib import Path
from t6mp_image import T6mpImage


def f(value):
    return struct.unpack('<I', struct.pack('<f', value))[0]


def case(kind, variant):
    image = T6mpImage()
    count = 256
    buf = image.alloc(1024)
    values = [((i * 17 % 97) - 48) / 64 for i in range(count)]
    image.wf(buf, *values)
    param = image.alloc(128)
    state_size = {'biquad': 32, 'compressor': 2176, 'futz': 80, 'voice-filter': 60}.get(kind, 32)
    state = image.alloc(state_size)
    temp0, temp1 = image.alloc(1024), image.alloc(1024)
    image.write(temp0, b'\x35' * 1024)
    image.write(temp1, b'\x53' * 1024)
    meter = image.alloc(4)
    image.wf(meter, -123)
    if kind == 'biquad':
        image.wf(param, .6, .1, -.2, -.4, .15)
        image.wf(state, .25, -.5, .1, -.2, 11, 12, 13, 14)
        fn, args = 0x57baf9, [param, state, count, buf]
    elif kind in ('low', 'high', 'peak', 'band'):
        fn = {'low': 0x64f354, 'high': 0x43a540, 'peak': 0x50ed63, 'band': 0x661a6d}[kind]
        args = [f(48000), f(1200 if variant else 60), f(.707), param] if kind == 'band' else [f(48000), f(-6 if variant else 3), f(1200 if variant else 60), f(.707), param]
    elif kind == 'compressor':
        image.w32(param, variant)
        image.wf(param + 4, .8, 1.1, .4, 4, .01, .2)
        image.wf(state + 4, .03, .8, .7, .12, -.05)
        fn, args = 0x594708, [count, f(48000), param, state, buf, meter]
    elif kind == 'futz':
        image.wf(param, .5 if variant else 0, 900, .707, -3, 250, .8, .4, .9, 1.1, .8, .95, .02, .3)
        image.wf(state + 68, .2)
        fn, args = 0x6f8a97, [param, state, f(48000), count, buf, temp0, temp1]
    elif kind == 'voice-filter':
        image.wf(param, 900, .4, .707, .01 if variant else 1, .01, .2)
        image.wf(state, 100, .8, 0, 0, .02, .1, 500)
        fn, args = 0x6e4fdf, [count, 48000, param, state, f(.08), buf]
    else:
        raise ValueError(kind)
    addresses = {'param': (param, 128), 'state': (state, state_size), 'buffer': (buf, 1024),
                 'temp0': (temp0, 1024), 'temp1': (temp1, 1024), 'meter': (meter, 4)}
    before = {n: image.read(a, size).hex() for n, (a, size) in addresses.items()}
    image.call(fn, args, limit=50_000_000)
    after = {n: image.read(a, size).hex() for n, (a, size) in addresses.items()}
    return {'kind': kind, 'variant': variant, 'address': hex(fn), 'before': before, 'after': after}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', required=True)
    args = parser.parse_args()
    cases = [case(kind, variant) for kind in ('biquad', 'low', 'high', 'peak', 'band', 'compressor', 'futz', 'voice-filter') for variant in (0, 1)]
    image = T6mpImage()
    Path(args.output).write_text(json.dumps({'source': 'unmodified t6mp executable; no code patches or callee hooks',
        'imageSha256': hashlib.sha256(image.img).hexdigest(), 'cases': cases}, indent=2) + '\n', encoding='utf-8')
    print(f'{len(cases)} complete original DSP transactions, all math callees unhooked')


if __name__ == '__main__':
    main()
