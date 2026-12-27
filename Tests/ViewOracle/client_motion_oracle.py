"""Unchanged client velocity pre-snapshot ABI and its shared trajectory helper.

No hooks or patches. This does not pretend to emulate the live vector allocator,
Nitrous driver, or full collision world. Those are separate integration gates.
"""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    cg = image.alloc(0x87700)
    centities = image.alloc(1792 * 0x380)
    image.w32(0x113f18c, cg)
    image.w32(0x1140878, centities)
    image.w32(cg, 5)
    image.w32(0x11c7840, 0)
    vm = 0x2e1a5d0 + 0x42a8
    stack = image.alloc(2048 * 8)
    server_before = image.read(0x2e1a5d0, 0x42a8)
    rows = []
    for number in [5] + list(range(0, 1024, 31)):
        image.w32(vm + 4, stack + 2047 * 8)
        image.w32(vm + 0x10, stack)
        image.w32(vm + 0x18, 0)
        image.w32(vm + 0x1c, 0)
        image.call(0x7ca990, (number, 0))
        assert image.r32(vm + 0x18) == 0
        assert image.r32(vm + 0x10) == stack
        rows.append(dict(entity=number, returns=0))
    tr = image.alloc(0x24)
    output = image.alloc(12)
    samples = []
    for kind in (0, 1, 3, 4, 8, 9, 10, 11, 12, 14):
        for time in (-250, 0, 99, 100, 101, 200, 500, 1000):
            image.w32(tr, kind)
            image.w32(tr + 4, 100)
            image.w32(tr + 8, 400)
            image.wf(tr + 12, 1.25, -17.5, 128.0)
            image.wf(tr + 24, 30.0, -64.0, 13.0)
            image.call(0x423eb0, (tr, time, output))
            samples.append(dict(type=kind, time=time, bits=image.rbits(output, 3)))
    assert image.read(0x2e1a5d0, 0x42a8) == server_before
    path = os.path.join(os.path.dirname(__file__), 'Data', 'client_motion.json')
    with open(path, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], serverVmUntouched=True,
                       noSnapshot=rows, trajectories=samples), out, indent=2)
    print(f'{len(rows)} unchanged velocity no-snapshot transactions and {len(samples)} shared trajectory samples PASS; no hooks or patches')


if __name__ == '__main__':
    run()
