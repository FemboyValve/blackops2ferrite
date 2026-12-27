"""Retail-client server-DObj arithmetic oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python dobj_oracle.py <output.json.gz> [case-count]
Replay: BlackOps2CSharpTests dobj-oracle <output.json.gz>

Runs, over fake DObj / XModel structures with random model shapes (1..4 models; parent tags 0xff or past the first model's bone count,
so the bone-transform branch of the bounds is never entered):
  DObjCalcBounds     00687930  (dobj, mins, maxs)
  DObj radius        008db300  (dobj) -> dobj + 0x58
  DObjGetContents    006ab680  (dobj) -> eax, through XModelGetContents 00471070 (XModel + 0xa0 | each collision map's +8)
"""
import sys, os, struct, json, random, gzip
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

image = T6mpImage()
r = random.Random(60027)
n = int(sys.argv[1 + 1]) if len(sys.argv) > 2 else 400
rows = []
for i in range(n):
    count = r.randrange(1, 5)
    shapes = []
    for m in range(count):
        mins = [-r.choice([0.0, 0.5, 2.0, 6.0, r.uniform(0, 40)]) for _ in range(3)]
        maxs = [r.choice([0.0, 0.5, 2.0, 12.0, r.uniform(0, 60)]) for _ in range(3)]
        shapes.append({'radius': r.choice([0.0, 1.0, r.uniform(0, 80)]), 'mins': mins, 'maxs': maxs, 'contents': r.choice([0, 0x2000, 0x2080, 0x1]),
                       'numBones': r.randrange(1, 12), 'collmaps': [r.choice([0, 0x40, 0x800000, 0x2000]) for _ in range(r.randrange(0, 3))],
                       'tag': 0xff if m == 0 or r.random() < 0.6 else 100 + r.randrange(0, 50)})
    image.reset_heap()
    models = []
    for s in shapes:
        x = image.alloc(0xf8)
        image.write(x + 4, bytes([s['numBones']]))
        image.wf(x + 0xa8, s['radius'])
        image.wf(x + 0xac, *s['mins'])
        image.wf(x + 0xb8, *s['maxs'])
        image.w32(x + 0xa0, s['contents'])
        maps = []
        for c in s['collmaps']:
            cm = image.alloc(0x20)
            image.w32(cm + 8, c)
            maps.append(cm)
        arr = image.alloc(4 * max(1, len(maps)) + 4)
        for k, cm in enumerate(maps):
            image.w32(arr + 4 * k, cm)
        image.write(x + 0xdc, bytes([len(maps)]))
        image.w32(x + 0xe0, arr)
        models.append(x)
    dobj = image.alloc(0x7c)
    arr = image.alloc(4 * count + count + 4)
    for k, x in enumerate(models):
        image.w32(arr + 4 * k, x)
    for k, s in enumerate(shapes):
        image.write(arr + 4 * count + k, bytes([s['tag']]))
    image.write(dobj + 9, bytes([count]))
    image.w32(dobj + 0x78, arr)
    mins_out = image.alloc(16)
    maxs_out = image.alloc(16)
    image.call(0x687930, [dobj, mins_out, maxs_out])
    row = {'shapes': shapes, 'mins': image.rf(mins_out, 3), 'maxs': image.rf(maxs_out, 3)}
    image.call(0x8db300, [dobj])
    row['radius'] = image.rf(dobj + 0x58)[0]
    row['contents'] = image.call(0x6ab680, [dobj]) & 0xffffffff
    rows.append(row)
with gzip.open(sys.argv[1], 'wt') as f:
    json.dump({'dobj': rows}, f, separators=(',', ':'))
print('retail DObj cases', len(rows))
