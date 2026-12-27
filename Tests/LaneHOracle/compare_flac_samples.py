"""Compare every actual Raid sample against an independent reconstructed-client decoder.

The exact retail libFLAC version is unknown. Original callback low-WORD behavior
is authenticated separately; libFLAC 1.2.1 is the reconstructed-client reference.
No game or audio device is launched. Production test executable must support:
  --decode-flac INPUT OUTPUT CHANNELS SAMPLE_RATE FRAME_COUNT
"""
import argparse
import hashlib
import os
from pathlib import Path
import struct
import subprocess

p = argparse.ArgumentParser()
p.add_argument('--reference-decoder', type=Path, required=True)
p.add_argument('--production-decoder', type=Path, required=True)
p.add_argument('--output', type=Path, required=True)
p.add_argument('--game-dir', type=Path, default=Path(os.environ.get('T6_GAME_DIR',
    'C:/Program Files (x86)/Steam/steamapps/common/Call of Duty Black Ops II')))
a = p.parse_args()
a.output.mkdir(parents=True, exist_ok=True)
with (a.game_dir / 'sound/mpl_raid.all.sabs').open('rb') as bank:
    header = bank.read(2048)
    assert struct.unpack_from('<I', header)[0] == 0x23585532
    count = struct.unpack_from('<I', header, 20)[0]
    toc, checksum = struct.unpack_from('<2Q', header, 40)
    bank.seek(toc)
    entries = bank.read(count * 20)
    bank.seek(checksum)
    checksums = bank.read(count * 16)
    assert count == 2, ('Raid evidence changed', count)
    for index in range(count):
        asset, size, offset, frames, rate_index, channels, loop, codec = struct.unpack_from(
            '<4I4B', entries, index * 20)
        bank.seek(offset)
        encoded = bank.read(size)
        assert hashlib.md5(encoded).digest() == checksums[index*16:(index+1)*16]
        assert codec == 8 and encoded[:4] == b'fLaC'
        info = int.from_bytes(encoded[18:26], 'big')
        rate = info >> 44
        bits = ((info >> 36) & 31) + 1
        assert bits == 16 and ((info >> 41) & 7) + 1 == channels
        assert info & 0xfffffffff == frames
        payload = a.output / f'{asset:08x}.flac'
        reference = a.output / f'{asset:08x}.reference.s16le'
        production = a.output / f'{asset:08x}.production.s16le'
        payload.write_bytes(encoded)
        result = subprocess.run([str(a.reference_decoder.resolve()), str(payload.resolve()),
            str(reference.resolve())], check=True, capture_output=True, text=True)
        expected_info = f'frames={frames} channels={channels} rate={rate} bits=16'
        assert result.stdout.strip() == expected_info, result.stdout
        subprocess.run([str(a.production_decoder.resolve()), '--decode-flac',
            str(payload.resolve()), str(production.resolve()), str(channels), str(rate),
            str(frames)], check=True)
        expected = reference.read_bytes()
        actual = production.read_bytes()
        assert len(expected) == frames * channels * 2
        assert actual == expected, ('Decoded PCM mismatch', hex(asset), len(actual), len(expected))
        print(f'actualRaid asset={asset:08x} frames={frames} channels={channels} rate={rate} '
              f'allSamplesEqual=true PCM_SHA256={hashlib.sha256(actual).hexdigest()} '
              f'STREAMINFO_MD5={encoded[26:42].hex()} PASS')
print('Entire actual Raid FLAC16 decoded sample comparison PASS')
