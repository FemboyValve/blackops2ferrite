"""Retail destructible stage / hidden-part oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python destructible_oracle.py <output.json.gz> [case-count]
Replay: BlackOps2CSharpTests projectile-oracle <output.json.gz>   (the "destructible" rows; T6ServerGame.Destructible_StageIndex /
        Destructible_HiddenParts / XModelBoneIndex)

Fake DestructibleDef (+4 model, +0xc numPieces, +0x10 pieces), pieces (0x138: 5 stages of 0x30 {showBone u16 +0, breakHealth float +4,
physPreset +0x2c}, health dword +0x110, hideBones[5] +0x124), an XModel (numBones byte +4, bone names u16[] at +8), an instance (+4 piece
states, +0x14 def) and piece states (0x18: health short +0, burn handle +4) are built at the unicorn heap; the routines run on them:
  Destructible_StageIndex  00556360 (def, piece, health)
  Destructible_HiddenParts 0057a490 (inst, partBits)   -- called repeatedly with the states changed between calls (the lifecycle: the
                                                          bits only accumulate; a stage change shows the new stage's bone, re-hides nothing)
  XModelBoneIndex          00440a10 (model, name, 0, &out)
Each row carries the heap image (bytes from 0x40000000) so the replay lays out the same structures at the same addresses.
"""
import sys, os, struct, json, random, gzip, base64
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, HEAP

image = T6mpImage()
r = random.Random(0x57a490)
n = int(sys.argv[2]) if len(sys.argv) > 2 else 400
FRACTIONS = [0.0, 0.25, 0.5, 0.75, 1.0, 0.1, 0.9]
rows = []
for case in range(n):
    image.reset_heap()
    num_pieces = r.randrange(1, 7)
    num_bones = r.choice([1, 8, 31, 32, 33, 64, 100, 159, 160, 200, 255])
    names = r.sample(range(1, 4000), num_bones)
    model = image.alloc(0xf8)
    image.write(model + 4, bytes([num_bones]))
    arr = image.alloc(2 * num_bones + 2)
    image.write(arr, struct.pack('<%dH' % num_bones, *names))
    image.w32(model + 8, arr)
    pieces = image.alloc(0x138 * num_pieces)
    states = image.alloc(0x18 * num_pieces)
    stage_names = []
    for p in range(num_pieces):
        base = pieces + 0x138 * p
        shown = r.randrange(0, 6)            # stages 0..shown-1 show a bone, the rest do not (also: all five, none)
        fractions = sorted(r.choice(FRACTIONS) for _ in range(5))
        for s in range(5):
            st = base + 0x30 * s
            name = r.choice(names + [r.randrange(4000, 4100)]) if s < shown or r.random() < 0.15 else 0
            image.write(st, struct.pack('<H', name))
            image.wf(st + 4, fractions[s] if r.random() < 0.85 else r.uniform(0, 1))
            image.w32(st + 0x2c, r.choice([0, 0, 0x1234]))
        image.w32(base + 0x110, r.choice([1, 10, 100, 255, 1000]))
        image.w32(base + 0x124, 0)
        for k in range(5):
            image.w32(base + 0x124 + 4 * k, r.choice([0, 0, 0xffffffff, r.getrandbits(32)]))
    d = image.alloc(24)
    image.w32(d + 4, model)
    image.w32(d + 0xc, num_pieces)
    image.w32(d + 0x10, pieces)
    inst = image.alloc(0x70)
    image.w32(inst + 4, states)
    image.w32(inst + 0x14, d)
    bits = image.alloc(32)
    for k in range(5):
        image.w32(bits + 4 * k, r.choice([0, r.getrandbits(32)]))
    heap_image = base64.b64encode(image.read(HEAP, image.heap - HEAP)).decode()     # before the calls: the replay writes each call's states itself
    calls = []
    for step in range(r.randrange(1, 5)):
        for p in range(num_pieces):
            ph = image.r32(pieces + 0x138 * p + 0x110)
            health = r.choice([ph, ph // 2, ph // 4, 1, 0, -1, ph + 5, r.randrange(0, ph + 1)])
            image.write(states + 0x18 * p, struct.pack('<h', max(-32768, min(32767, health))))
            image.w32(states + 0x18 * p + 4, r.choice([0, 0, 0, 7]))
        stage = [image.call(0x556360, [d, p, struct.unpack('<h', image.read(states + 0x18 * p, 2))[0]]) & 0xffffffff for p in range(num_pieces)]
        image.call(0x57a490, [inst, bits])
        calls.append({'states': base64.b64encode(image.read(states, 0x18 * num_pieces)).decode(), 'stage': stage,
                      'bits': list(struct.unpack('<8I', image.read(bits, 32)))})
    # bone lookups (hit, miss; the index byte = base + position)
    lookups = []
    for name in [r.choice(names), 4000 + r.randrange(0, 50), 0]:
        out = image.alloc(4)
        hit = image.call(0x440a10, [model, name, 0, out]) & 0xff
        lookups.append({'name': name, 'hit': hit, 'index': image.read(out, 1)[0] if hit else 0})
    rows.append({'heap': heap_image, 'def': d, 'model': model, 'inst': inst, 'bits': bits,
                 'pieces': num_pieces, 'calls': calls, 'lookups': lookups})
with gzip.open(sys.argv[1], 'wt') as f:
    json.dump({'destructible': rows}, f, separators=(',', ':'))
print('retail destructible cases', len(rows), 'calls', sum(len(c['calls']) for c in rows))
