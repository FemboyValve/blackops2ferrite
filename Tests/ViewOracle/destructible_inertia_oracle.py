"""Complete unchanged client nuge::calc_box_inertia 00a0b9c0.
No hooks or patched instructions. Final mass scaling mirrors the caller's SSE divss/mulss.
This is a physics arithmetic oracle, never a C# build runner.
"""
import hashlib, json, random, struct
from pathlib import Path
from t6mp_image import T6mpImage, T6MP

f = lambda v: struct.unpack('<f', struct.pack('<f', v))[0]
bits = lambda v: struct.unpack('<I', struct.pack('<f', v))[0]
t = T6mpImage()
dims, output, volume = t.alloc(12), t.alloc(12), t.alloc(4)
rng = random.Random(0xa0b9c0)
cases = []
for index in range(96):
    values = [f(rng.uniform(.05, 250)) for _ in range(3)]
    mass = f(rng.uniform(.01, 1000))
    t.write(dims, struct.pack('<3f', *values)); t.write(output, bytes([0x5a]) * 12)
    t.call(0xa0b9c0, [dims, output, volume])
    raw = struct.unpack('<3f', t.read(output, 12))
    captured_volume = struct.unpack('<f', t.read(volume, 4))[0]
    scale = f(mass / captured_volume)
    cases.append(dict(dimensions=[bits(v) for v in values], mass=bits(mass),
        volume=bits(captured_volume), inertia=[bits(f(v * scale)) for v in raw]))
path = Path(__file__).parent / 'Data/destructible_inertia.json'
path.write_text(json.dumps(dict(imageSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),
    entry='00a0b9c0', completeBody=True, hooks=[], cases=cases), indent=2))
print(f'{len(cases)} complete unchanged client inertia transactions; no hooks.')
