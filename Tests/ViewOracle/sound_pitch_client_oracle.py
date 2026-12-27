"""Complete original client pitch-decoder transactions, without callee hooks.

Scratch buffers and decoder state are caller inputs. Every byte of decoder state,
fraction, planar output and the seven intermediate buffers is retained.
"""
import argparse
import hashlib
import json
import struct
from pathlib import Path
from t6mp_image import T6mpImage


def run_case(channels, count, head, pitch, fraction, frames):
    image = T6mpImage()
    state = image.alloc(64)
    # sd_decoder_output: data +0, head +4, count +8 (paired callee/PDB layout).
    image.w32(state, ring_address := image.alloc(0x4000))
    image.w32(state + 4, head)
    image.w32(state + 8, count)
    ring = ring_address
    samples = [((i * 173 + i // 7 * 13) % 65536) - 32768 for i in range(8192)]
    image.write(ring, struct.pack('<8192h', *samples))
    fraction_address = image.alloc(4)
    image.wf(fraction_address, fraction)
    output = image.alloc(2048)
    image.write(output, b'\xa5' * 2048)
    short_buffers = [image.alloc(1024) for _ in range(3)]
    float_buffers = [image.alloc(2048) for _ in range(4)]
    for address in short_buffers:
        image.write(address, b'\x5a' * 1024)
    for address in float_buffers:
        image.write(address, b'\x3c' * 2048)
    before = {'state': image.read(state, 64).hex(), 'fraction': image.read(fraction_address, 4).hex()}
    pitch_bits = struct.unpack('<I', struct.pack('<f', pitch))[0]
    function = 0x896bf0 if channels == 1 else 0x896de0
    image.call(function, [state, ring, pitch_bits, fraction_address, output, frames,
                          *short_buffers, *float_buffers], limit=20_000_000)
    after = {'state': image.read(state, 64).hex(), 'fraction': image.read(fraction_address, 4).hex(),
             'output': image.read(output, 2048).hex(),
             'shortBuffers': [image.read(a, 1024).hex() for a in short_buffers],
             'floatBuffers': [image.read(a, 2048).hex() for a in float_buffers]}
    return {'channels': channels, 'count': count, 'head': head, 'pitch': pitch,
            'fraction': fraction, 'frames': frames, 'before': before, 'after': after}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', required=True)
    args = parser.parse_args()
    cases = []
    for channels in (1, 2):
        for count, head, pitch, fraction, frames in (
                (1024, 1536, 1, 0, 256), (1024, 8, .5, .25, 256),
                (1024, 16, 1.5, .75, 256), (512, 600, 2, .5, 256),
                (128, 160, 1, 0, 256), (4, 20, 1, .75, 256),
                (3, 9, .5, .5, 256), (256, 256, 1, 0, 256)):
            cases.append(run_case(channels, count, head, pitch, fraction, frames))
    image = T6mpImage()
    output = {'source': 'unmodified t6mp executable; no code patches or callee hooks',
              'imageSha256': hashlib.sha256(image.img).hexdigest(), 'cases': cases}
    Path(args.output).write_text(json.dumps(output, indent=2) + '\n', encoding='utf-8')
    print(f'{len(cases)} complete original pitch-decoder transactions; no hooks')


if __name__ == '__main__':
    main()
