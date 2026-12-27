"""Execute isolated retail goal routines only; never launch the game or reference rebuild.
python goals_oracle.py emits replay.json from E:\\GudStuff\\t6mp.exe.
"""
import hashlib
import json
from pathlib import Path
import random
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP

image = T6mpImage()
bot = image.alloc(0x510)
client = image.alloc(0x4e180)
ent = image.alloc(0x31c)
position = image.alloc(12)
node = image.alloc(0x90)
out = image.alloc(12)
image.w32(0x291c0c0, client)
image.w32(0x2366bb4, bot)
events = []
clears = []

def hook(uc, address, size, unused):
    if address not in (0x66b740, 0x415b40, 0x6b0030):
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x415b40:
        events.append(image.r32(sp + 8))
    if address == 0x6b0030:
        clears.append(1)
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

image.uc.hook_add(UC_HOOK_CODE, hook)
rng = random.Random(0x510)
cases = []

def fbits(value): return struct.unpack('<I', struct.pack('<f', value))[0]

for case in range(256):
    before = bytearray(0x510)
    struct.pack_into('<I', before, 0, ent)
    for slot in range(4):
        o = 4 + slot * 32
        values = [rng.randrange(-500, 501) / 4 for _ in range(3)]
        struct.pack_into('<3fIfiHHi', before, o, *values, node if rng.randrange(2) else 0,
                         rng.randrange(-50, 51) / 4, rng.randrange(-100, 101), rng.randrange(6), 0, rng.randrange(-1, 5))
    image.write(bot, before)
    image.w32(0x2367318, 5000)
    notify, priority = rng.randrange(7), rng.randrange(-1, 7)
    radius = rng.randrange(-80, 81) / 4
    pos = [rng.randrange(-1000, 1001) / 8 for _ in range(3)]
    use_node = case % 3 == 0
    image.wf(position, *pos)
    image.wf(node + 0x18, *pos)
    events.clear()
    added = image.call(0x597340, [bot, position, node if use_node else 0, fbits(radius), priority, notify]) & 0xff
    after_add = image.read(bot, 0x84)
    add_events = list(events)
    current = image.call(0x81d590, regs={'edi': bot})
    current = current - bot if current else -1
    has = image.call(0x6d2d70, [client, notify]) & 0xff
    image.wf(out, 9, 8, 7)
    found = image.call(0x431ea0, [client, notify, out]) & 0xff
    goal = image.rf(out, 3) if found else None
    origin = list(pos) if case % 4 == 0 else [rng.randrange(-500, 501) / 4 for _ in range(3)]
    # Include exact-radius boundaries (retail uses a strict COMISS comparison).
    if case % 8 == 0:
        origin = [pos[0] + radius, pos[1], pos[2]]
    image.wf(ent + 0x134, *origin)
    at = image.call(0x68cd20, [client, notify]) & 0xff
    events.clear()
    clears.clear()
    image.call(0x52b060, [client, notify])
    cases.append(dict(before=before[:0x84].hex(), position=pos, node=node if use_node else 0,
        radius=radius, priority=priority, notify=notify, time=5000, added=bool(added), afterAdd=after_add.hex(),
        addEvents=add_events, current=current, found=bool(found), has=bool(has), goal=goal, origin=origin,
        at=bool(at), afterCancel=image.read(bot, 0x84).hex(), cancelEvents=list(events), clears=len(clears)))

destination = Path(__file__).with_name('replay.json')
destination.write_text(json.dumps(dict(retailSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(), cases=cases),
                                  separators=(',', ':')))
print(f'{len(cases)} retail goal transactions -> {destination}')
