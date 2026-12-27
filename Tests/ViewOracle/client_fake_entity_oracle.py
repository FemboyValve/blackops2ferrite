"""Unchanged paired client005e78b0 allocation; zero hooks or code patches."""
import json
import sys
from t6mp_image import T6mpImage

t = T6mpImage()
centities = t.alloc(1792 * 0x380)
t.w32(0x1140878, centities)
t.write(0x11422e0, bytes(96))
t.w32(0x10aa21c, 0)
results = []
for expected in range(768):
    result = t.call(0x5e78b0, [0])
    assert result == expected
    entity = centities + (1024 + result) * 0x380
    assert t.r32(entity + 0x1dc) == 1024 + result
    assert t.r32(entity + 0x378) == 2
    assert t.r32(0x10aa21c) == expected + 1
    results.append(result)
assert t.call(0x5e78b0, [0]) == 0xffffffff
for hole in [767, 32, 0, 31, 512, 127]:
    word = 0x11422e0 + 4 * (hole >> 5)
    t.w32(word, t.r32(word) & ~(0x80000000 >> (hole & 31)))
    t.w32(0x10aa21c, t.r32(0x10aa21c) - 1)
holes = []
for expected in [0, 31, 32, 127, 512, 767]:
    result = t.call(0x5e78b0, [0])
    assert result == expected
    holes.append(result)
assert t.r32(0x10aa21c) == 768
assert t.call(0x5e78b0, [0]) == 0xffffffff
output = dict(Source='005e78b0',Hooks=0,Patches=0,Capacity=768,
              FirstEntity=1024,Sequential=results,HoleReuse=holes,FullResult=-1)
if len(sys.argv) > 1:
    with open(sys.argv[1], 'w', encoding='utf-8') as f:
        json.dump(output, f, indent=2)
        f.write('\n')
print('unchanged paired client fake entity allocator:776 transactions passed; hooks=0 patches=0')
