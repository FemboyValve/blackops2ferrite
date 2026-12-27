"""Full original SD_MixVoice, including decoder/read, pitch, DSP and pan callees.

No code patches/callee hooks. Every numeric voice byte, parameter byte, PCM ring
and complete nine-bus image is recorded. Pointer words remain caller-owned inputs.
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


def run_case(channels, mode):
    image = T6mpImage()
    voice, param, buses, ring = image.alloc(384), image.alloc(256), image.alloc(9 * 6144), image.alloc(16384)
    image.w32(voice, 2)
    image.w32(voice + 16, 256)
    image.wf(voice + 24, .25)
    image.w32(voice + 72, 1)
    image.w32(voice + 80, ring)
    image.w32(voice + 84, 16)
    image.w32(voice + 88, 1024)
    image.w32(voice + 96, 1)
    image.w32(voice + 268, channels)
    image.w32(param + 8, 1)
    image.wf(param + 12, 48000, -6 if mode == 'occlusion' else 0, .4)
    image.wf(param + 24, .5 if mode == 'futz' else 0)
    image.wf(param + 88, .7, .3, .2, .05, .1, .15, .2, .5, .25, .03, .13, .19)
    image.wf(param + 136, .1, .2, .3, .01, .12, .17, .07, .05, .15, .02, .08, .09)
    image.wf(param + 184, 1.5 if mode == 'pitch' else 1)
    image.w32(param + 196, int(mode == 'pitch'))
    image.wf(buses, *[((i * 7 % 31) - 15) / 1024 for i in range(13824)])
    samples = [((i * 173 + i // 7 * 13) % 65536) - 32768 for i in range(8192)]
    image.write(ring, struct.pack('<8192h', *samples))
    gate, _, invalid_pitch = mode.partition(':')
    if gate == 'paused':
        image.w32(param + 188, 1)
    elif gate == 'start-paused':
        image.w32(param + 192, 1)
    elif gate == 'done':
        image.w32(voice + 4, 1)
    elif gate == 'inactive':
        image.w32(voice, 1)
    elif gate == 'free':
        image.w32(voice, 0)
    elif gate == 'not-primed':
        image.w32(voice + 16, 0)
        image.w32(voice + 88, 128)
        image.w32(voice + 72, 0)
    elif gate in ('starving', 'no-decoder-short'):
        image.w32(voice + 88, 128)
        image.w32(voice + 92, 5)
        if mode == 'starving':
            image.w32(voice + 76, image.alloc(36))
    if invalid_pitch:
        # All gates must avoid interpreting inactive channel/bus/pitch words.
        image.w32(param + 8, 0xffffffff)
        image.w32(param + 184, {'zero': 0, 'negative': 0xbf800000,
                              'infinity': 0x7f800000, 'nan': 0x7fc12345}[invalid_pitch])
    addresses = {'voice': (voice, 384), 'param': (param, 256), 'buses': (buses, 9 * 6144), 'ring': (ring, 16384)}
    before = {n: packed(image.read(a, size)) for n, (a, size) in addresses.items()}
    result = image.call(0x897290, [voice, buses, ring], regs={'eax': 0 if gate == 'null-param' else param}, limit=60_000_000)
    after = {n: packed(image.read(a, size)) for n, (a, size) in addresses.items()}
    return {'channels': channels, 'mode': mode, 'nullParam': gate == 'null-param',
            'result': bool(result & 0xff), 'before': before, 'after': after}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', required=True)
    args = parser.parse_args()
    cases = [run_case(channels, mode) for channels in (1, 2) for mode in
             ('dry', 'pitch', 'occlusion', 'futz', 'paused', 'start-paused', 'done', 'inactive', 'not-primed', 'starving', 'no-decoder-short')]
    cases += [run_case(0, gate + ':' + pitch) for gate in
              ('free', 'inactive', 'done', 'paused', 'start-paused', 'not-primed', 'null-param')
              for pitch in ('zero', 'negative', 'infinity', 'nan')]
    cases.append(run_case(0, 'free'))
    image = T6mpImage()
    Path(args.output).write_text(json.dumps({'source': 'complete unmodified SD_MixVoice plus all decoder, DSP, math and pan callees; no hooks',
        'imageSha256': hashlib.sha256(image.img).hexdigest(), 'encoding': 'base64(zlib(full original bytes))', 'cases': cases}, indent=2) + '\n', encoding='utf-8')
    print(f'{len(cases)} complete original mono/stereo mixer-voice transactions, no hooks')


if __name__ == '__main__':
    main()
