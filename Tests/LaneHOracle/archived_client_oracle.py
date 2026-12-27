"""Unchanged t6mp archived client and frame selection routines.

Only the native cache decoder boundary is controlled. Timestamp/HUD copying,
client lookup, existence rejection and frame clamping/search execute retail bytes.
This does not prove packet visibility, compressed archive decoding or killcam UI.
"""
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

t = T6mpImage()
frame = t.alloc(64)
clients = t.alloc(0x2b30 * 2)
archive = t.alloc(4)
ps = t.alloc(0x2a08)
cs = t.alloc(0x120)
health = t.alloc(4)
flags = t.alloc(4)
mode = 'client'
available = set()
visited = []

def hook(uc, address, size, user):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x5c6a15:
        assert t.read(address, 5) == bytes.fromhex('e816a40300')
        uc.reg_write(UC_X86_REG_EAX, frame)
        uc.reg_write(UC_X86_REG_EIP, address + 5)
    elif address == 0x600ebd:
        index = t.r32(sp)
        assert [t.r32(sp + 4), t.r32(sp + 8)] == [0, 1]
        visited.append(index)
        uc.reg_write(UC_X86_REG_EAX, frame if index in available else 0)
        uc.reg_write(UC_X86_REG_EIP, address + 5)

t.uc.hook_add(UC_HOOK_CODE, hook)
t.w32(0x291c0b0, 10000)
t.w32(0x291c0cc, 2)
t.w32(0x291c128, clients)
t.w32(frame + 4, 8500)
t.w32(frame + 0x10, 2)
t.w32(frame + 0x1c, 0)
t.w32(clients, 1)
t.w32(clients + 8, 7)
t.w32(clients + 0x2b30, 1)
t.w32(clients + 0x2b30 + 8, 9)
source = clients + 0x128
timestamps = [0, 0x1c, 0x88, 0xc0, 0x20c, 0x590]
hud_fields = [0x34, 0x20, 0x24, 0x30, 0x14]
for i, offset in enumerate(timestamps):
    t.w32(source + offset, (i + 1) * 111)
t.w32(source + 0x238, 73)
t.w32(source + 0x18, 12)
t.w32(source + 0xbec, 50)
for h in range(2):
    base = source + 0x1b00 + h * 0x7c
    t.write(base + 0x70, bytes([1]))
    for i, offset in enumerate(hud_fields):
        t.w32(base + offset, (i + 1) * 17 if h == 0 else 0)
# A sentinel after the first absent HUD must not be retimed.
t.w32(source + 0x1b00 + 2 * 0x7c + 0x34, 999)

def read_client(client=7, output=ps):
    t.w32(archive, 1500)
    return t.call(0x5c6a00, [client, 0, archive, output, cs, 0, health, flags])

assert read_client() == 1
assert t.r32(health) == 73 and t.r32(flags) == 12
assert t.r32(cs) == 7
for i, offset in enumerate(timestamps):
    assert t.r32(ps + offset) == (i + 1) * 111 + 1500
assert t.r32(ps + 0xbec) == 1550
for i, offset in enumerate(hud_fields):
    assert t.r32(ps + 0x1b00 + offset) == (i + 1) * 17 + 1500
    assert t.r32(ps + 0x1b00 + 0x7c + offset) == 0
assert t.r32(ps + 0x1b00 + 2 * 0x7c + 0x34) == 999
for offset in timestamps:
    t.w32(source + offset, 0)
t.w32(source + 0xbec, 0)
assert read_client() == 1
assert all(t.r32(ps + offset) == 0 for offset in timestamps)
assert t.r32(ps + 0xbec) == 1500
assert read_client(output=0) == 1
assert read_client(client=8) == 0
t.w32(clients, 0)
assert read_client() == 0

frame_cases = [
    (10, 1, {9}, [], 0, 0),
    (10, 50, {9}, [9], frame, 50),
    (10, 150, {8}, [7, 8], frame, 100),
    (10, 1000, {0}, [0], frame, 500),
    (1500, 100000, {300}, [300], frame, 60000),
    (10, 100, set(), [8, 9], 0, 0),
    (10, -1, set(), [], 0, -1),
]
for count, delay, frames, calls, result, adjusted in frame_cases:
    available = frames
    visited.clear()
    t.w32(0x291c100, count)
    t.w32(archive, delay)
    assert t.call(0x600e30, [archive]) == result
    assert visited == calls, (visited, calls)
    assert t.r32(archive) == adjusted & 0xffffffff
print('unchanged archived client: retiming/HUD/null output/missing/existence + 7 native frame selection cases PASS')
