"""Retail-client grenade launch arithmetic oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python proj_oracle.py <output.json.gz> [case-count]
Replay: BlackOps2CSharpTests projectile-oracle <output.json.gz>

Routines run whole over fake structures (the image's own static g_entities array is not touched):
  * G_InitGrenadeMovement 005fc210 over random start / direction / rotate / rotateType / holdrand (00d51934) / level.time (02367318) /
    lag compensation time (grenade + 0x250): the trajectories, angles and spin of the new grenade and the holdrand it leaves.
  * Weapon_Throw_Grenade 004cdc70 with G_FireGrenade 005ed5b0 replaced by a recorder (its arguments are the toss velocity the routine
    computed; it returns a fake grenade with a random trDelta): the toss velocity from random weapon definition members and aim axes, and the
    grenade's trDelta after it inherits the thrower's velocity.
  * InitGrenadeTimer 008344b0 (register call) over random definition members, cooked time, level.time and lag.
  * vectoangles 005cd2a0 over random directions (the atan2 of the CRT's SSE2 routine, in the image).
The G_FireGrenade launch-time delay (005ed69f..) is part of that function and is covered by the arithmetic of the delay replayed from
its instructions in the static review, not here.
"""
import sys, os, struct, json, random, gzip, math
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_XMM0

image = T6mpImage()
u = image.uc
LEVEL_TIME = 0x2367318
HOLDRAND = 0xd51934
NUM_ENTITIES = 0x2366b8c
FIRE_GRENADE = 0x5ed5b0

grenade = image.alloc(0x31c)
fake_ent = image.alloc(0x31c)
fake_client = image.alloc(0x6000)
wp = image.alloc(0x50)
wpdef = image.alloc(0xa00)
fire_grenade_result = image.alloc(0x31c)
vec_start = image.alloc(16)
vec_dir = image.alloc(16)
recorded = []
fire_mode = False


def hook(uc, a, size, data):
    if fire_mode and a == FIRE_GRENADE:
        sp = uc.reg_read(UC_X86_REG_ESP)
        args = [image.r32(sp + 4 + 4 * i) for i in range(7)]
        recorded.append({'start': image.rf(args[1], 3), 'dir': image.rf(args[2], 3), 'weapon': args[3], 'model': args[4] & 0xff,
                         'rotate': args[5], 'fuse': args[6]})
        uc.reg_write(UC_X86_REG_EAX, fire_grenade_result)
        uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)


u.hook_add(UC_HOOK_CODE, hook)
r = random.Random(600271)


def rf(lo, hi):
    return r.uniform(lo, hi)


def vec(lo, hi):
    return [rf(lo, hi) for _ in range(3)]


def special_dirs():
    return [[0.0, 0.0, 0.0], [0.0, 0.0, 1.0], [0.0, 0.0, -1.0], [1.0, 0.0, 0.0], [0.0, -1.0, 0.0], [-0.0, -0.0, 0.0],
            [300.0, 0.0, 150.0], [0.5, 0.5, 0.5]]


movement = []
fire_mode = False
n = int(sys.argv[2]) if len(sys.argv) > 2 else 600
for i in range(n):
    if i < len(special_dirs()):
        d = special_dirs()[i]
    else:
        d = vec(-1500.0, 1500.0) if i % 3 else vec(-2.0, 2.0)
    case = {'start': vec(-3000, 3000), 'dir': d, 'rotate': r.randrange(2), 'rotateType': r.choice([0, 1, 2, 3]),
            'holdrand': r.getrandbits(32), 'time': r.randrange(0, 600000), 'lag': r.choice([0, 0, -50, -17, 33, r.randrange(-200, 50)])}
    image.write(grenade, bytes(0x31c))
    image.w32(grenade + 0x250, case['lag'])
    image.w32(LEVEL_TIME, case['time'])
    image.w32(HOLDRAND, case['holdrand'])
    image.wf(vec_start, *case['start'])
    image.wf(vec_dir, *case['dir'])
    image.call(0x5fc210, [grenade, vec_start, vec_dir, case['rotate'], case['rotateType']])
    case['out'] = {
        'posType': image.read(grenade + 0xc, 1)[0], 'posTime': image.r32(grenade + 0x10), 'posBase': image.rbits(grenade + 0x18, 3),
        'posDelta': image.rbits(grenade + 0x24, 3), 'aposType': image.read(grenade + 0x30, 1)[0], 'aposTime': image.r32(grenade + 0x34),
        'aposDuration': image.r32(grenade + 0x38), 'aposBase': image.rbits(grenade + 0x3c, 3), 'aposDelta': image.rbits(grenade + 0x48, 3),
        'origin': image.rbits(grenade + 0x134, 3), 'angles': image.rbits(grenade + 0x140, 3), 'flag': image.r32(grenade + 0x238),
        'holdrand': image.r32(HOLDRAND)}
    movement.append(case)

# vectoangles
angles = []
out = image.alloc(16)
for i in range(int(n * 2)):
    d = special_dirs()[i] if i < len(special_dirs()) else (vec(-1.0, 1.0) if i % 2 else vec(-5000.0, 5000.0))
    image.wf(vec_dir, *d)
    image.call(0x5cd2a0, [vec_dir, out])
    angles.append({'dir': d, 'out': image.rbits(out, 3)})

# Weapon_Throw_Grenade (G_FireGrenade recorded)
fire_mode = True
throws = []
for i in range(n):
    case = {
        'speed': r.choice([0, 1200, 600, r.randrange(0, 2500)]), 'speedUp': r.choice([0, 100, r.randrange(-100, 400)]),
        'speedRelUp': r.choice([0, 250, r.randrange(-100, 400)]), 'speedForward': r.choice([0, 0, r.randrange(-300, 300)]),
        'forward': vec(-1, 1), 'up': vec(-1, 1), 'muzzle': vec(-3000, 3000),
        'psVelocity': r.choice([[0.0, 0.0, 0.0], vec(-300, 300)]), 'fuse': r.randrange(0, 5000), 'aiFuse': r.randrange(0, 5000),
        'delta': vec(-1500, 1500), 'client': 1, 'grenType': r.getrandbits(32), 'model': r.randrange(0, 5),
    }
    if i < 2:
        case['forward'] = [0.0, 0.0, 0.0]
        case['speedForward'] = 100
    image.write(wp, bytes(0x50))
    image.write(wpdef, bytes(0xa00))
    image.write(fake_ent, bytes(0x31c))
    image.write(fake_client, bytes(0x6000))
    image.write(fire_grenade_result, bytes(0x31c))
    image.wf(wp, *case['forward'])
    image.wf(wp + 0x18, *case['up'])
    image.wf(wp + 0x24, *case['muzzle'])
    image.w32(wp + 0x44, wpdef)
    image.w32(wpdef + 0x6c4, case['speed'])
    image.w32(wpdef + 0x6c8, case['speedUp'])
    image.w32(wpdef + 0x6cc, case['speedRelUp'])
    image.w32(wpdef + 0x6d0, case['speedForward'])
    image.w32(wpdef + 0x54c, case['fuse'])
    image.w32(wpdef + 0x550, case['aiFuse'])
    image.w32(fake_ent + 0x154, fake_client)
    image.wf(fake_client + 0x34, *case['psVelocity'])
    image.w32(fake_client + 0xa4, 0xffffffff)          # groundEntityNum -1: no mover
    image.w32(fake_client + 0xfc, 0)                   # eFlags: no vehicle gunner
    image.w32(NUM_ENTITIES, 0x400)
    image.wf(fire_grenade_result + 0x24, *case['delta'])
    image.w32(fire_grenade_result + 0x250, 0)          # no lag compensation: the catch-up run is not part of this check
    recorded.clear()
    image.call(0x4cdc70, [fake_ent, case['grenType'], case['model'], wp, 0])
    rec = recorded[0]
    case['recorded'] = rec
    case['outDelta'] = image.rbits(fire_grenade_result + 0x24, 3)
    throws.append(case)
fire_mode = False

# InitGrenadeTimer 008344b0: eax = grenade, edx = parent, edi = fuse, esi = weapon definition
timers = []
timer_def = wpdef
for i in range(n):
    case = {'activate': r.choice([0, 0, 200, r.randrange(0, 500)]), 'fuse': r.choice([0, -1, 500, r.randrange(-100, 5000)]),
            'client': r.randrange(2), 'timed': r.randrange(2), 'cooked': r.choice([0, 0, 1500, r.randrange(-500, 3000)]),
            'time': r.randrange(0, 900000), 'lag': r.choice([0, -40, r.randrange(-200, 50)]), 'nextthink': r.choice([0, 0, 4242])}
    image.write(grenade, bytes(0x31c))
    image.write(fake_ent, bytes(0x31c))
    image.write(fake_client, bytes(0x6000))
    image.write(wpdef, bytes(0xa00))
    image.w32(wpdef + 0x6d8, case['activate'])
    image.write(wpdef + 0x73a, bytes([case['timed']]))
    if case['client']:
        image.w32(fake_ent + 0x154, fake_client)
        image.w32(fake_client + 0x60, case['cooked'])
    image.w32(grenade + 0x250, case['lag'])
    image.w32(grenade + 0x1a4, case['nextthink'])
    image.w32(LEVEL_TIME, case['time'])
    image.call(0x8344b0, [], regs={'eax': grenade, 'edx': fake_ent, 'edi': case['fuse'] & 0xffffffff, 'esi': wpdef})
    case['out'] = {'nextthink': image.r32(grenade + 0x1a4), 'spawn': image.r32(grenade + 0x234),
                   'cooked': image.r32(fake_client + 0x60) if case['client'] else 0}
    timers.append(case)

with gzip.open(sys.argv[1], 'wt') as f:
    json.dump({'movement': movement, 'angles': angles, 'throws': throws, 'timers': timers}, f, separators=(',', ':'))
print('retail grenade launch cases', len(movement), len(angles), len(throws), len(timers))
