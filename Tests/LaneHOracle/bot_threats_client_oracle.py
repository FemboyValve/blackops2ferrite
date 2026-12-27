"""Full unchanged Bot_GetThreats590900 + facing81d810 + sort4ca7e0.

Inputs are native entity/actor/sentient/client stores. No call is intercepted.
Dedicated CoDMPServer0056fc80 has the same entity eligibility offsets; native
actor_t+8 is sentient_t, whose team+4 and scriptOwner EntHandle+8 are authenticated
against Engine/include/ghidra_types.h. The excluded entity pointer+164 is
destructible; actor+158 is included, rather than rejected.
"""
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn.x86_const import UC_X86_REG_EAX

t = T6mpImage()
entities = 0x21ef7c0
bot = t.alloc(0x510)
ps = t.alloc(0x5800)
output = t.alloc(0x3000)
actor = t.alloc(12)
sentient = t.alloc(12)


def setup(team=1):
    t.write(entities, bytes(6 * 0x31c))
    t.w32(bot, entities)
    t.w32(entities + 0x154, ps)
    t.w32(ps + 0x54f4, team)
    t.w32(0x2366b80, ps)
    t.w32(0x2366b8c, 4)
    t.write(0x24e56c6, struct.pack('<H', 37))
    t.wf(ps + 0x1f8, 0, 0, 0)
    t.write(actor, bytes(12))
    t.write(sentient, bytes(12))
    for i in range(1, 4):
        e = entities + i * 0x31c
        t.w32(e, i)
        t.write(e + 0xfb, b'\1')
        t.write(e + 0x16f, b'\1')
        t.w32(e + 0x1a8, 100)
        t.write(e + 0x7a, struct.pack('<H', 0x3ff2))
        t.wf(e + 0x134, i * 100, 0, 0)


def run(expected, fov=-1):
    t.call(0x590900, [bot, struct.unpack('<I', struct.pack('<f', fov))[0], output, 1024])
    count = t.uc.reg_read(UC_X86_REG_EAX)
    actual = [t.r32(t.r32(output + i * 12)) for i in range(count)]
    assert actual == expected, (actual, expected)


setup(); run([1, 2, 3])
one = entities + 0x31c
for offset, value, width in [(0xfb,0,1),(0x16f,0,1),(0x164,1,4),(0x188,0x20,4),
                             (0x176,37,2),(0x1a8,0,4),(0,0x3ff,4),(0,0x3fe,4)]:
    setup()
    t.write(one + offset, value.to_bytes(width, 'little'))
    run([2, 3])
setup(); t.write(one + 0x7a, struct.pack('<H', 0x3ff1)); run([2, 3])
setup(); t.write(one + 0x7a, struct.pack('<H', 2)); run([2, 3])
setup(team=0); t.write(one + 0x7a, struct.pack('<H', 0x3ff1)); run([1, 2, 3])
setup(); t.w32(one + 0x158, actor); run([1, 2, 3])
setup(); t.w32(one + 0x158, actor); t.w32(actor + 8, sentient); t.w32(sentient + 4, 1); run([2, 3])
setup(); t.w32(one + 0x158, actor); t.w32(actor + 8, sentient); t.w32(sentient + 4, 2); run([1, 2, 3])
setup(); t.w32(one + 0x158, actor); t.w32(actor + 8, sentient); t.w32(sentient + 4, 2)
t.write(sentient + 8, struct.pack('<H', 1)); run([2, 3])
setup(); t.wf(one + 0x134, 10, 10, 0); run([1, 2, 3], .9)
setup(); t.wf(one + 0x134, -100, 1, 0); run([2, 3], 0)

# Exact type priority, near-distance boundaries, ties, insertion, partition and ninther.
sort = t.alloc(1024 * 12)
sort_entities = t.alloc(1024 * 0x31c)
expected_orders = {
    5: [3,0,4,1,2],
    17: [12,9,6,3,15,0,13,5,4,1,11,10,2,16,8,7,14],
    33: [27,12,9,21,6,18,24,3,30,15,0,20,13,5,29,26,19,25,4,11,32,17,1,10,31,23,2,16,22,8,7,14,28],
    41: [33,9,27,6,12,18,39,3,24,30,15,36,0,21,20,13,5,4,25,17,1,19,26,32,2,23,16,37,29,34,40,11,31,10,38,22,8,7,28,14,35],
    65: [33,6,48,27,12,54,18,60,39,24,45,3,9,30,51,0,21,15,36,57,42,63,13,41,20,5,40,61,32,4,25,53,52,17,37,1,49,34,62,55,26,19,47,11,46,38,10,31,59,44,2,23,16,58,8,64,29,50,43,22,14,7,28,35,56],
}
for count, expected in expected_orders.items():
    for i in range(count):
        e = sort_entities + i * 0x31c
        t.w32(e, i)
        t.write(e + 0xd8, struct.pack('<H', 1 if i % 3 == 0 else 0))
        t.w32(sort + i * 12, e)
        t.wf(sort + i * 12 + 4, (i % 7) * .1, 3025 if i % 4 == 0 else 100 if i % 4 == 1 else 5000)
    t.call(0x4ca7e0, [sort, sort + count * 12, count, 0x81d990])
    assert [t.r32(t.r32(sort + i * 12)) for i in range(count)] == expected
count = 33
for i in range(count):
    e = sort_entities + i * 0x31c
    t.w32(e, i)
    t.write(e + 0xd8, struct.pack('<H', 1 if i % 3 == 0 else 0))
    t.w32(sort + i * 12, e)
    t.wf(sort + i * 12 + 4, (i % 7) * .1, 3025 if i % 4 == 0 else 100 if i % 4 == 1 else 5000)
t.call(0x4ca7e0, [sort, sort + count * 12, 0, 0x81d990])
assert [t.r32(t.r32(sort + i * 12)) for i in range(count)] == [9,6,27,12,18,24,21,3,30,15,0,20,13,5,19,4,25,32,17,31,16,1,29,26,11,10,23,2,8,22,7,28,14]
print('unchanged client:18 full threat scan groups +6 exact original sort transactions PASS')
