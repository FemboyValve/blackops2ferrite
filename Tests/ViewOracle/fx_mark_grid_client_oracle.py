"""Complete unchanged client mark cell and linked grid admission routines.

Only original grid data are prepared. No hooks or instruction replacements.
Cleanup scheduling is tested separately against recovered source behavior.
"""
import hashlib
import json
import os
import random
import struct
import sys
from pathlib import Path
sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage, T6MP


def hash_cell(cell):
    x, y, z = [v & 65535 for v in cell]
    return (z * 0x3d - ((y << 16) | x) * 0x4b - ((z << 16) | y) * 0x5f) & 255


def run():
    t = T6mpImage()
    position, result = t.alloc(12), t.alloc(8)
    marks, entries = t.alloc(0x26630), t.alloc(24)
    t.w32(0x21b29e8, marks)
    rng = random.Random(0x555b70)
    rows = []
    for index in range(256):
        values = [rng.uniform(-800000, 800000) for _ in range(3)]
        if index < 32:
            # Both sides of signed boundaries, with actual binary32 inputs.
            boundary = (index // 4 - 4) * 20
            epsilon = [-0.001, 0, 0.001, 19.999][index % 4]
            values = [boundary + epsilon, -boundary - epsilon, epsilon]
        t.wf(position, *values)
        values = t.rf(position, 3)
        t.call(0x623610, [result, position])
        cell = list(struct.unpack('<hhh', t.read(result, 6)))
        bucket = hash_cell(cell)
        count = index % 12
        # Put a colliding nonmatching cell first: admission must walk next.
        collision = [((cell[0] + 256 + 32768) & 65535) - 32768, cell[1], cell[2]]
        assert collision != cell and hash_cell(collision) == bucket
        t.write(entries, struct.pack('<IhhhH', entries + 12, *collision, 31))
        t.write(entries + 12, struct.pack('<IhhhH', 0, *cell, count))
        t.w32(marks + 0xc00 + bucket * 4, entries)
        occupied = bool(t.call(0x453d10, [0, position]) & 255)
        t.w32(marks + 0xc00 + bucket * 4, 0)
        absent = bool(t.call(0x453d10, [0, position]) & 255)
        rows.append(dict(position=values, cell=cell, hash=bucket, count=count,
            occupied=occupied, absent=absent, collision=collision))
    target = Path(__file__).parent / 'Data/fx_mark_grid_client.json'
    target.write_text(json.dumps(dict(imageSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),
        routines=['00623610', '00453d10'], hooks=[], completeBodies=True, cases=rows), indent=2))
    print(f'{len(rows)} complete unchanged cell conversions and {len(rows) * 2} client grid admission calls; no hooks.')


if __name__ == '__main__':
    run()
