"""Run complete unchanged t6mp mark-context comparator and triangle predicate.

Registers come from the original FX_CompareMarkTris call at 00812f31;
there are no hooks, replacement instructions, or simulated engine callbacks.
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


def run():
    t = T6mpImage()
    a, b = t.alloc(12), t.alloc(12)
    random_source = random.Random(0x552f20)
    rows = []
    for index in range(512):
        ca = [random_source.randrange(256) for _ in range(4)] + [random_source.randrange(1792)]
        cb = [random_source.randrange(256) for _ in range(4)] + [random_source.randrange(1792)]
        # Exercise every successive comparator tie and MSB type distinction.
        for field in range(index % 6):
            cb[field if field < 5 else 4] = ca[field if field < 5 else 4]
        if index % 8 == 0:
            cb = ca[:]
        ia, ib = random_source.randrange(765), random_source.randrange(765)
        t.write(a, struct.pack('<HHHBBBBH', ia, 0, 0, *ca))
        t.write(b, struct.pack('<HHHBBBBH', ib, 0, 0, *cb))
        comparison = t.call(0x812eb0, regs={'esi': a + 6, 'edx': b + 6})
        comparison = comparison if comparison < 0x80000000 else comparison - 0x100000000
        predicate = t.call(0x812f20, [a, b]) & 255
        rows.append(dict(a=ca, b=cb, indexA=ia, indexB=ib, comparison=comparison, before=bool(predicate)))
    target = Path(__file__).parent / 'Data/fx_mark_contexts_client.json'
    target.write_text(json.dumps(dict(imageSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),
        routines=['00812eb0', '00812f20'], hooks=[], completeBodies=True, cases=rows), indent=2))
    print(f'{len(rows)} unchanged complete client mark-context and triangle comparisons; no hooks.')


if __name__ == '__main__':
    run()
