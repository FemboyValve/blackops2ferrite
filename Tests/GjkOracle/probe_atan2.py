import gzip
import json, random, struct, sys
from retail_image import RetailImage
img = RetailImage()
f = img.addr('___libm_sse2_atan2')
rng = random.Random(1)
def dbits(v): return struct.unpack('<Q', struct.pack('<d', v))[0]
vectors = []
specials = [0.0, -0.0, 1.0, -1.0, 1e-310, -1e-310, 1e308, float('inf'), float('-inf'), float('nan')]
cases = [(y, x) for y in specials for x in specials]
for _ in range(20000):
    y = struct.unpack('<f', struct.pack('<f', rng.uniform(-200, 200)))[0]
    x = struct.unpack('<f', struct.pack('<f', rng.uniform(-200, 200)))[0]
    cases.append((y, x))
for _ in range(2000):
    cases.append((rng.uniform(-1, 1) * 10 ** rng.randint(-40, 40), rng.uniform(-1, 1) * 10 ** rng.randint(-40, 40)))
for y, x in cases:
    img.call(f, xmm={0: dbits(y), 1: dbits(x)})
    r = img.xmm(0) & 0xffffffffffffffff
    vectors.append(['%016x' % dbits(y), '%016x' % dbits(x), '%016x' % r])
with gzip.open(sys.argv[1], 'wt') as out:
    json.dump(vectors, out)
print(len(vectors))
