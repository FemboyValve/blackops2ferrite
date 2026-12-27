"""Execute unchanged paired-client dissociation and all callees; no intercepted calls."""
from pathlib import Path
import sys
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
pool = 0x235e758
entities = 0x21ef7c0
clients = t.alloc(72 * 0x5800)
for dead in (0, 1, 17, 71):
    t.write(pool, bytes(72 * 0x8c))
    t.write(entities, bytes(72 * 0x31c))
    t.write(clients, bytes(72 * 0x5800))
    t.w32(0x2366ba8, pool)
    for i in range(72):
        s, e, c = pool + i * 0x8c, entities + i * 0x31c, clients + i * 0x5800
        t.w32(s, e); t.w32(s + 4, i % 10); t.write(s + 0x80, bytes([1]))
        t.w32(e, i); t.w32(e + 0x154, c); t.w32(e + 0x15c, s)
        t.w32(c + 0x64, dead if i % 2 else 123)
        for k in range(4): t.w32(s + 0x4c + k * 4, dead if k % 2 else 123)
    initial = t.read(pool, 72 * 0x8c)
    t.call(0x62ac90, [pool + dead * 0x8c])
    for i in range(72):
        s, c = pool + i * 0x8c, clients + i * 0x5800
        expected = bytearray(initial[i * 0x8c:(i + 1) * 0x8c])
        if i == dead: expected[4:8] = (9).to_bytes(4, 'little')
        elif dead:
            for k in (1,3): expected[0x4c + k * 4:0x50 + k * 4] = bytes(4)
        assert t.read(s, 0x8c) == bytes(expected), (dead, i)
        assert t.r32(c + 0x64) == (dead if i == dead and i % 2 else 1022 if i % 2 else 123)
# Real EntHandle allocation/list removal and attacker accounting, unmodified callees.
t.call(0x69b6f0)
dying, target = pool + 17 * 0x8c, pool + 18 * 0x8c
t.w32(dying + 0x2c, 777); t.w32(target + 0x30, 5)
t.call(0x4b6280, [entities + 18 * 0x31c], regs={'ecx': dying + 0x3c})
assert t.r32(dying + 0x3c) & 65535 == 19
t.call(0x62ac90, [dying])
assert t.r32(dying + 0x3c) == 0 and t.r32(dying + 0x2c) == 0 and t.r32(target + 0x30) == 4

# Full free preserves non-field bytes, dissociates peers, releases all owned handles,
# and clears pool inuse last. All actor slots are genuinely inactive input storage.
actors = t.alloc(32 * 0x2720)
t.w32(0x2366bac, actors)
for offset in (8, 0x34, 0x38, 0x40):
    t.call(0x4b6280, [entities + 18 * 0x31c], regs={'ecx': dying + offset})
t.w32(dying + 0x44, 0x12345678)
t.call(0x5ff1a0, [dying])
assert t.r32(entities + 17 * 0x31c + 0x15c) == 0
assert t.read(dying + 0x80, 1) == b'\0'
assert all(t.r32(dying + offset) == 0 for offset in (8,0x34,0x38,0x3c,0x40))
assert t.r32(dying + 0x44) == 0x12345678
print('unchanged client four complete72-sentient images + realhandle/targetaccounting + fullfree PASS')

# Actual claimed node and two overlap owners.
t.w32(0x2e1a200, t.alloc(0x80000)) # Actual empty server entity hash table: no registered notify listeners.
world = t.alloc(32)
nodes = t.alloc(3 * 0x90)
t.w32(0xd70874, world); t.w32(world + 12, nodes)
t.w32(dying + 0x64, nodes); t.write(dying + 0x70,b'\1')
t.write(nodes + 0x38, (1).to_bytes(2,'little') + (2).to_bytes(2,'little'))
t.write(nodes + 0x90 + 0x6a,(1).to_bytes(2,'little'))
t.write(nodes + 0x120 + 0x6a,(2).to_bytes(2,'little'))
for n in (nodes,nodes+0x90,nodes+0x120):
    t.call(0x48da40,[dying],regs={'ecx':n+0x44});t.w32(n+0x48,0x7fffffff)
t.call(0x62ac90,[dying])
assert t.r32(dying+0x64)==0 and t.read(dying+0x70,1)==b'\0'
assert t.r32(nodes+0x44)==0 and t.r32(nodes+0x48)==0
assert t.r32(nodes+0x90+0x44)==0 and t.r32(nodes+0x90+0x48)==0
assert t.r32(nodes+0x120+0x44)!=0 and t.r32(nodes+0x120+0x48)==0x7fffffff
print('unchanged client claimednode notify+realSentientHandle removal+two overlap branches PASS')
