"""Retail piece-pool oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python pool_oracle.py <output.json.gz> [sequence-count]
Replay: BlackOps2CSharpTests projectile-oracle <output.json.gz>   (the "pool" rows; T6PiecePool)

Runs the REAL pool routines of the destructible pieces' pool on a fake buffer at the retail address (02bcfab0):
  create  0040f160 -> type 2 (005ad5e0)   alloc  005ce710 -> 005a5e30   free  0068d100 -> 004ad630
The only stubs: the two CRITICAL_SECTION imports (0453100 / 0524a70 call [0b70234] / [0b7023c], EnterCriticalSection /
LeaveCriticalSection of s_critSect[0x40]) return at once. After every operation the row records the return value, the pool header
(0x28 bytes), the free list walked from +0x14 and the SHA-1 of the whole buffer (so a stray byte anywhere fails).
Sequences: random alloc / free / double free / free(NULL) in pools of 0x200..0x12000 bytes (full pools, odd sizes, alignments 4/8/16), and
"lifetime" sequences: rounds of instance-sized (24 * pieces) allocations freed in random order, the pool kept between rounds (map restarts).
"""
import sys, os, struct, json, random, gzip, hashlib
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

POOL = 0x02bcfab0
NAME = 0x00c0d194
FILL = 0xa5
image = T6mpImage()
# EnterCriticalSection / LeaveCriticalSection (stdcall, one argument): a 'ret 4' stub.
STUB = image.alloc(16)
image.write(STUB, b'\xc2\x04\x00')
image.w32(0xb70234, STUB)
image.w32(0xb7023c, STUB)


def snapshot(size):
    header = list(struct.unpack('<10I', image.read(POOL, 0x28)))
    free, node, guard = [], header[5], 0
    while node and guard < 10000:
        free.append([node, image.r32(node + 4)])
        node = image.r32(node)
        guard += 1
    return {'header': header, 'free': free, 'sha1': hashlib.sha1(image.read(POOL, size)).hexdigest()}


def run_sequence(r, kind):
    size = r.choice([0x200, 0x400, 0x1000, 0x2000, 0x12000])
    image.write(POOL, bytes([FILL]) * 0x12000)
    ops = [{'op': 'create', 'size': size}]
    ret = image.call(0x40f160, [POOL, size, 2, 0, 0, NAME, 0])
    ops[0].update({'ret': ret, **snapshot(size)})
    live, dead = [], []

    def alloc(n, align):
        ret = image.call(0x5ce710, [POOL, n, align, 0])
        op = {'op': 'alloc', 'size': n, 'align': align, 'ret': ret, **snapshot(size)}
        ops.append(op)
        if ret:
            live.append(ret)

    def free(ptr):
        image.call(0x68d100, [POOL, ptr])
        ops.append({'op': 'free', 'ptr': ptr, **snapshot(size)})

    if kind == 'random':
        align = r.choice([4, 4, 4, 8, 16])
        for _ in range(r.randrange(20, 90)):
            c = r.random()
            if c < 0.55 or not live:
                alloc(r.choice([24 * r.randrange(1, 40), r.randrange(1, 300), 24, 48, r.randrange(1, size)]), align)
            elif c < 0.9:
                ptr = live.pop(r.randrange(len(live)))
                free(ptr)
                dead.append(ptr)
            elif c < 0.95 and dead:
                ptr = r.choice(dead)
                if POOL <= image.r32(ptr - 4) < POOL + size:    # retail reads [[ptr - 4]]: only a back pointer still inside the pool is safe
                    free(ptr)               # double free: the 0xdeadbeef marker is gone -> ignored
            else:
                free(0)
    else:
        for _ in range(r.randrange(2, 6)):          # map restarts: the pool and its handle survive
            for _ in range(r.randrange(1, 30)):
                alloc(24 * r.randrange(1, 40), 4)
            r.shuffle(live)
            while live:
                free(live.pop())
    return {'kind': kind, 'ops': ops}


r = random.Random(0x5d0fe0)
n = int(sys.argv[2]) if len(sys.argv) > 2 else 300
rows = [run_sequence(r, 'random' if i % 3 else 'lifetime') for i in range(n)]
with gzip.open(sys.argv[1], 'wt') as f:
    json.dump({'pool': rows}, f, separators=(',', ':'))
print('retail pool sequences', len(rows), 'operations', sum(len(s['ops']) for s in rows),
      'failed allocs', sum(1 for s in rows for o in s['ops'] if o['op'] == 'alloc' and o['ret'] == 0))
