"""Unchanged t6mp00643c60 angle-to-oriented-axis transactions.

The draw handler0080db70 samples radians at seed+12/13/14 and calls this
routine before common quad generation0080bb50. No hooks or patched bodies.
This isolates the authored rotated basis; rendering/culling are separate gates.
"""
import json
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

rows = []
for basis in [(1, 0, 0, 0, 1, 0, 0, 0, 1),
              (0, 1, 0, -1, 0, 0, 0, 0, 1),
              (.6, 0, .8, 0, 1, 0, -.8, 0, .6)]:
    for angles in [(0, 0, 0), (.5, -.75, 1.25), (-1.5, 2, -.25),
                   (0, 1.5707963267948966, 0), (3.141592653589793, 0, 0)]:
        t = T6mpImage()
        a, orientation, result = [t.alloc(n) for n in (12, 48, 36)]
        t.wf(a, *angles)
        t.wf(orientation, 11, 17, 23, *basis)
        t.call(0x643c60, [a, orientation, result])
        rows.append(dict(angles=t.rf(a, 3), basis=t.rf(orientation + 12, 9),
                         expected=t.rbits(result, 9)))
path = os.path.join(os.path.dirname(__file__), 'Data', 'fx_rotated_sprite_client.json')
with open(path, 'w', encoding='utf-8') as f:
    json.dump(rows, f, indent=2)
print(f'{len(rows)} unchanged client axis transactions captured: {path}')
