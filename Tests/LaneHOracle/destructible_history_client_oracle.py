"""Execute the complete unchanged client history producer 00673b70.

No calls, hooks, patched instructions or substitute resource owners are needed.
The five-word by-value ABI and genuine centity ownership offsets are retained.
"""
import hashlib
import json
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP

PIN = '7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752'
assert hashlib.sha256(open(T6MP, 'rb').read()).hexdigest() == PIN
t = T6mpImage()
cent, instance = t.alloc(0x380), t.alloc(0x70)
t.w32(cent + 0x2f0, instance)
cases = []

def run(name, records, incoming, vehicle, hit):
    t.write(instance, bytes(0x70))
    t.w32(cent + 0x2f4, 0x11223344 if vehicle else 0)
    t.write(instance + 0x6c, bytes([int(hit)]))
    for i, record in enumerate(records):
        t.write(instance + 0x1c + i * 16, struct.pack('<IIIi', *record))
    t.call(0x673b70, [cent, *incoming])
    result = [list(struct.unpack('<IIIi', t.read(instance + 0x1c + i * 16, 16))) for i in range(5)]
    cases.append(dict(name=name, history=records, incoming=incoming,
        vehicle=vehicle, hit=hit, output=result, output_hit=bool(t.read(instance + 0x6c, 1)[0])))

for vehicle in (False, True):
    for hit in (False, True):
        for occupied in range(6):
            records = [[10+i, 20+i, 30+i, 100+i] if i < occupied else [0,0,0,0] for i in range(5)]
            run(f'append-{vehicle}-{hit}-{occupied}', records, [0xffffffff, 0x12345678, 0x87654321, 200], vehicle, hit)
        for duplicate in range(5):
            records = [[10+i, 20+i, 30+i, 100+i] for i in range(5)]
            run(f'duplicate-{vehicle}-{hit}-{duplicate}', records, [0, 0xffffffff, 7, 100+duplicate], vehicle, hit)
        run(f'negative-time-{vehicle}-{hit}', [[1,2,3,-10]] + [[0,0,0,0]]*4, [4,5,6,-20], vehicle, hit)
        run(f'zero-time-{vehicle}-{hit}', [[1,2,3,100]] + [[0,0,0,0]]*4, [4,5,6,0], vehicle, hit)

path = os.path.join(os.path.dirname(__file__), 'Data', 'destructible_history_client.json')
with open(path, 'w', encoding='utf-8') as output:
    json.dump(dict(image_sha256=PIN, entry='00673b70', complete_body=True, hooks=[], cases=cases), output, indent=2)
print(f'Unchanged retail destructible history: {len(cases)} transactions captured; no hooks.')
