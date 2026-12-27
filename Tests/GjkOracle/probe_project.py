"""project (server 0x00743b40) vectors: random plane sets through the retail QP, isolated in unicorn.

Each scenario: a start point and up to 12 geom_plane slots (normal, arm, dist, lambda, right_side, enabled,
walkable, no_push_out). The output is the projected point and every slot's m_lambda afterwards.
"""
import gzip
import json
import math
import random
import struct
import sys

from retail_image import RetailImage

PROJECT = 0x00743b40


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def bits(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


def unit(rng):
    while True:
        v = [rng.uniform(-1, 1) for _ in range(3)]
        n = math.sqrt(sum(c * c for c in v))
        if n > 1e-3:
            return [f32(c / n) for c in v]


def scenario(rng, kind):
    start = [f32(rng.uniform(-50, 50)) for _ in range(3)]
    count = rng.randint(0, 12) if kind != 'many' else rng.randint(4, 12)
    planes = []
    base = unit(rng)
    for i in range(count):
        if kind == 'near' and planes and rng.random() < 0.5:
            # near-parallel / duplicate normals exercise the pivot epsilons
            other = planes[rng.randrange(len(planes))]['n']
            jitter = rng.choice([0.0, 1e-6, 1e-4, 1e-2])
            n = [f32(c + rng.uniform(-jitter, jitter)) for c in other]
        elif kind == 'floor' and rng.random() < 0.6:
            n = [f32(rng.uniform(-0.3, 0.3)), f32(rng.uniform(-0.3, 0.3)), f32(rng.uniform(0.7, 1.0))]
        elif kind == 'wedge':
            n = [f32(c + rng.uniform(-0.6, 0.6)) for c in base]
        else:
            n = unit(rng)
        d = sum(a * b for a, b in zip(n, start))
        rs = f32(d + rng.uniform(-40, 20))
        planes.append({
            'n': n,
            'arm': [f32(rng.uniform(-15, 15)) for _ in range(3)],
            'dist': f32(rng.uniform(-100, 100)),
            'lambda': f32(rng.choice([0.0, -1.0, 3.0])),
            'rs': rs,
            'enabled': 1 if rng.random() < 0.9 else 0,
            'walkable': rng.randint(0, 1),
            'npo': rng.randint(0, 1),
        })
    return start, planes


def main(out_path):
    img = RetailImage()
    rng = random.Random(7)
    vectors = []
    kinds = ['random', 'near', 'floor', 'wedge', 'many']
    for index in range(6000):
        kind = kinds[index % len(kinds)]
        start, planes = scenario(rng, kind)
        img.reset_heap()
        arr = img.alloc(0x1810)
        for i, p in enumerate(planes):
            a = arr + i * 0x30
            img.wf(a, *p['n'])
            img.wf(a + 0x10, *p['arm'])
            img.wf(a + 0x20, p['dist'], p['lambda'], p['rs'])
            img.write(a + 0x2c, bytes([p['enabled'], p['walkable'], p['npo'], 0]))
        img.w32(arr + 0x1800, arr)
        img.w32(arr + 0x1804, len(planes))
        start_addr = img.alloc(16)
        img.wf(start_addr, *start, 0.0)
        out = img.alloc(16)
        img.call(PROJECT, (start_addr, arr, out))
        result = img.rfbits(out, 3)
        lambdas = [img.rfbits(arr + i * 0x30 + 0x24)[0] for i in range(len(planes))]
        vectors.append({
            'start': [bits(v) for v in start],
            'planes': [{
                'n': [bits(v) for v in p['n']], 'arm': [bits(v) for v in p['arm']],
                'dist': bits(p['dist']), 'lambda': bits(p['lambda']), 'rs': bits(p['rs']),
                'enabled': p['enabled'], 'walkable': p['walkable'], 'npo': p['npo']} for p in planes],
            'result': result,
            'lambdas': lambdas,
        })
    with gzip.open(out_path, 'wt') as out:
        json.dump(vectors, out)
    print(len(vectors))


if __name__ == '__main__':
    main(sys.argv[1])
