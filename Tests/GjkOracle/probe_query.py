"""gjk_trace_aabb (server 0x00741590) and sort_gi_list (0x00853400) vectors, isolated in unicorn."""
import gzip
import json
import random
import struct
import sys

from retail_image import RetailImage

TRACE_AABB = 0x00741590
SORT_GI_LIST = 0x00853400


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def bits(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


def main(out_path):
    img = RetailImage()
    rng = random.Random(5)
    trace = []
    for i in range(20000):
        img.reset_heap()
        p0 = [f32(rng.uniform(-100, 100)) for _ in range(3)]
        if rng.random() < 0.5:
            d = [f32(rng.uniform(-150, 150)) for _ in range(3)]
        else:
            d = [f32(rng.choice([0.0, rng.uniform(-2, 2), rng.uniform(-150, 150)])) for _ in range(3)]
        lo = [f32(rng.uniform(-60, 40)) for _ in range(3)]
        hi = [f32(l + rng.choice([rng.uniform(0, 80), rng.uniform(0, 0.3)])) for l in lo]
        if rng.random() < 0.3:
            # start near a face: inside the 0.0625 / 0.125 tolerance bands
            axis = rng.randrange(3)
            p0[axis] = f32(hi[axis] + rng.choice([-0.2, -0.1, -0.05, 0.0, 0.03, 0.0625, 0.1, 0.125, 0.2]))
        a_p0, a_d, a_lo, a_hi, a_t = (img.alloc(16) for _ in range(5))
        img.wf(a_p0, *p0); img.wf(a_d, *d); img.wf(a_lo, *lo); img.wf(a_hi, *hi); img.wf(a_t, -7.0)
        result = img.call(TRACE_AABB, (a_d, a_lo, a_t), regs={'eax': a_p0, 'edx': a_hi}) & 0xff
        trace.append([[bits(v) for v in p0], [bits(v) for v in d], [bits(v) for v in lo], [bits(v) for v in hi],
                      result, img.rfbits(a_t)[0]])
    sort = []
    for i in range(3000):
        img.reset_heap()
        n = rng.randint(0, 24)
        pool = [0.0, 0.0, 0.25, 0.5, 1.0]
        times = [f32(rng.choice(pool) if rng.random() < 0.4 else rng.uniform(0, 1)) for _ in range(n)]
        infos = []
        for t in times:
            gi = img.alloc(0x40)
            img.wf(gi + 0x2c, t)
            infos.append(gi)
        arr = img.alloc(4 * max(1, n))
        for k, gi in enumerate(infos):
            img.w32(arr + 4 * k, gi)
        img.call(SORT_GI_LIST, (arr, n))
        order = [infos.index(img.r32(arr + 4 * k)) for k in range(n)]
        sort.append([[bits(t) for t in times], order])
    with gzip.open(out_path, 'wt') as out:
        json.dump({'trace_aabb': trace, 'sort_gi_list': sort}, out)
    print(len(trace), len(sort))


if __name__ == '__main__':
    main(sys.argv[1])
