"""Retail-client weapon placement/state and impact arithmetic oracle.

Usage: python riot_oracle.py <output.json.gz> [placement-case-count]
Replay: BlackOps2CSharpTests riotshield-oracle <output.json.gz>

BG_CanPlaceRiotshield_Box 0063a700 runs with scripted trace_t results; the
handler's arguments, result, outOrigin and outAngles are recorded. Dvar_GetInt
and Dvar_GetFloat are replaced by their typed memory reads over supplied dvars.

PM_Weapon_RiotshieldStart 00953730 runs the complete client function over all
64 combinations of weapon type/index, placement, old/current attack, pm_type.
Only placement, weapon accessors and animation callback are hooked: held model
and predictable-event writes use actual retail code. Placement itself is
independently exercised above; this is not the whole PM_Weapon client twin.

Bullet_Process 0081c091..0081c0ca runs the inlined explosion cone calculation,
including the original client CRT cosf. A ret marks the isolated section end.
No retail executable is launched. T6MP_EXE may override E:/GudStuff/t6mp.exe.
"""
import sys, os, struct, json, random, gzip
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_XMM0
image = T6mpImage()
u = image.uc
tracehook = image.alloc(16)
image.write(tracehook, b'\xc3')
image.w32(17078480 + 36, tracehook)
image.write(4460640, bytes.fromhex('8b4424048b4018c3'))
image.write(6022896, bytes.fromhex('8b442404d94018c3'))
ps = image.alloc(10760)
origin = image.alloc(12)
angles = image.alloc(12)
D = [image.fake_dvar(6), image.fake_dvar(2), image.fake_dvar(2), image.fake_dvar(2)]
for a, d in zip([52754468, 54702596, 54702644, 54702536], D):
    image.w32(a, d)
current = None
calls = []
state_mode = False
state_place = False
state_anims = []
wpdef = image.alloc(2448)
variant = image.alloc(512)
pm = image.alloc(624)
pml = image.alloc(256)
image.w32(variant + 8, wpdef)
image.w32(variant + 480, 750)
image.w32(wpdef + 1072, 150)

def hook(uc, a, size, data):
    if state_mode and a in (6530816, 5785328, 4241760, 4249296, 6104240, 4537776):
        sp = uc.reg_read(UC_X86_REG_ESP)
        if a == 4537776:
            state_anims.append([image.r32(sp + 8), image.r32(sp + 12), image.r32(sp + 16)])
        ret = {6530816: int(state_place), 5785328: wpdef, 4241760: variant, 4249296: 750, 6104240: 500, 4537776: 0}[a]
        uc.reg_write(UC_X86_REG_EAX, ret)
        uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)
        return
    if a != tracehook:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    args = [image.r32(sp + 4 + i * 4) for i in range(8)]
    calls.append([image.rf(args[i], 3) for i in range(1, 5)] + [args[5], args[6]])
    t = current['traces'][len(calls) - 1]
    b = bytearray(48)
    struct.pack_into('<3f', b, 0, *t['normal'])
    struct.pack_into('<f', b, 16, t['fraction'])
    struct.pack_into('<I', b, 28, t['type'])
    struct.pack_into('<H', b, 32, t['id'])
    b[42] = t['all']
    b[43] = t['solid']
    image.write(args[0], b)
u.hook_add(UC_HOOK_CODE, hook)
r = random.Random(953730)
rows = []
for index in range(int(sys.argv[2]) if len(sys.argv) > 2 else 800):
    current = {'origin': [r.uniform(-2000, 2000) for _ in range(3)], 'yaw': r.choice([0.0, 90.0, 180.0, 270.0, r.uniform(-360, 360)]), 'view': r.choice([60.0, 40.0, 11.0]), 'lean': r.choice([0.0, -0.5, 0.5]), 'eflags': r.choice([0, 16384]), 'standing': 60, 'limits': [r.choice([15.0, 30.0, 90.0]), r.choice([15.0, 30.0, 90.0]), r.choice([50.0, 100.0, 1000.0])], 'traces': []}
    for n in range(2):
        current['traces'].append({'normal': r.choice([[0.0, 0.0, 1.0], [0.3, 0.0, 0.9539392], [0.0, 0.6, 0.8], [0.0, 0.0, 0.69]]), 'fraction': r.choice([1.0, 0.0, 5e-05, 0.25, 0.5, 0.75]), 'type': r.choice([1, 2, 3, 4]), 'id': r.choice([1022, 0, 8]), 'all': int(r.random() < 0.08), 'solid': int(r.random() < 0.08)})
    image.write(ps, bytes(10760))
    image.wf(ps + 40, *current['origin'])
    image.wf(ps + 508, current['yaw'])
    image.wf(ps + 520, current['view'])
    image.wf(ps + 144, current['lean'])
    image.w32(ps + 252, current['eflags'])
    image.w32(ps + 416, 3)
    image.w32(D[0] + 24, 60)
    for d, v in zip(D[1:], current['limits']):
        image.wf(d + 24, v)
    calls = []
    result = image.call(6530816, [ps, origin, angles, 1, 0])
    current['result'] = result
    current['outOrigin'] = image.rf(origin, 3)
    current['outAngles'] = image.rf(angles, 3)
    current['calls'] = calls
    rows.append(current)
states = []
state_mode = True
for kind in [0, 8]:
    for weapon in [0, 1]:
        for place in [False, True]:
            for old in [False, True]:
                for held in [False, True]:
                    for pmtype in [0, 10]:
                        image.write(ps, bytes(10760))
                        image.write(pm, bytes(624))
                        image.write(pml, bytes(256))
                        image.w32(ps + 4, pmtype)
                        image.w32(ps + 440, weapon)
                        image.w32(ps + 584, weapon)
                        image.w32(ps + 464, 30)
                        image.w32(wpdef + 28, kind)
                        image.w32(pm, ps)
                        image.w32(pm + 8, 2147483648 if held else 0)
                        image.w32(pm + 68, 2147483648 if old else 0)
                        image.write(pm + 604, b'\x01')
                        state_place = place
                        state_anims = []
                        image.call(9778992, [pm, pml])
                        states.append({'kind': kind, 'weapon': weapon, 'place': place, 'old': old, 'held': held, 'pmtype': pmtype, 'state': image.r32(ps + 464), 'time': image.r32(ps + 76), 'delay': image.r32(ps + 80), 'anim': image.r32(ps + 1408), 'flags': image.r32(ps + 16), 'model': image.read(ps + 584 + 25, 1)[0], 'sequence': struct.unpack('<H', image.read(ps + 344, 2))[0], 'event': image.r32(ps + 348), 'parm': image.r32(ps + 364), 'anims': state_anims})
state_mode = False
cones = []
image.write(8503498, b'\xc3')
for degrees in [-360.0, -90.0, 0.0, 45.0, 90.0, 179.99999, 180.0, 180.00001, 360.0] + [r.uniform(-720, 720) for _ in range(1000)]:
    image.wf(wpdef + 1728, degrees)
    image.w32(wpdef + 1720, 1)
    image.call(8503441, regs={'esi': wpdef})
    cones.append([image.r32(wpdef + 1728), u.reg_read(UC_X86_REG_XMM0) & 4294967295])
with gzip.open(sys.argv[1], 'wt') as f:
    json.dump({'placements': rows, 'states': states, 'cones': cones}, f, separators=(',', ':'))
print('retail shield placement cases', len(rows))
