"""Retail-client rocket launch arithmetic oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python rocket_oracle.py <output.json.gz> [case-count]
Replay: BlackOps2CSharpTests projectile-oracle <output.json.gz>   (the file may also hold the grenade families of proj_oracle.py: run both and merge
        with `python rocket_oracle.py <out> <n> --merge <proj_oracle_output>`)

Weapon_RocketLauncher_Fire 00652ce0 runs whole (the CRT's tanf a7476a, gunrandom 0086a070 and G_random 0067e090 are the image's own) with
G_FireRocket 0066f7d0 replaced by a recorder, WeaponDef lookup 005846f0 and BG_GetFireType 00573df0 replaced by constants:
  * the aim direction G_FireRocket receives (spread disc, normalisation), the launch position, the gun velocity;
  * the knockback added to the shooter's velocity (fire type != 0, the held-weapons-only dvar 00242231c);
  * the holdrand (00d51934) the routine leaves.
"""
import sys, os, struct, json, random, gzip
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

image = T6mpImage()
u = image.uc
HOLDRAND = 0xd51934
NUM_ENTITIES = 0x2366b8c
LEVEL_TIME = 0x2367318
FIRE_ROCKET = 0x66f7d0
WEAPON_DEF = 0x5846f0
FIRE_TYPE = 0x573df0
KNOCKBACK_DVAR = 0x242231c

fake_ent = image.alloc(0x31c)
fake_client = image.alloc(0x6000)
wp = image.alloc(0x50)
wpdef = image.alloc(0xa00)
rocket = image.alloc(0x31c)
zero_vec = image.alloc(16)
dvar = image.alloc(0x40)
recorded = []
state = {'fireType': 0, 'full': False}


def hook(uc, a, size, data):
    if state['full']:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    if a == FIRE_ROCKET:
        args = [image.r32(sp + 4 + 4 * i) for i in range(7)]
        recorded.append({'launch': image.rbits(args[2], 3), 'dir': image.rbits(args[3], 3), 'gunVel': image.rbits(args[4], 3),
                         'weapon': args[1], 'target': args[5], 'targetOffset': args[6]})
        uc.reg_write(UC_X86_REG_EAX, rocket)
        uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)
    elif a == WEAPON_DEF:
        uc.reg_write(UC_X86_REG_EAX, wpdef)
        uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)
    elif a == FIRE_TYPE:
        uc.reg_write(UC_X86_REG_EAX, state['fireType'])
        uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)


u.hook_add(UC_HOOK_CODE, hook)
r = random.Random(52013)


def rf(lo, hi):
    return r.uniform(lo, hi)


def vec(lo, hi):
    return [rf(lo, hi) for _ in range(3)]


def unit():
    v = vec(-1, 1)
    n = sum(x * x for x in v) ** 0.5 or 1.0
    return [x / n for x in v]


n = int(sys.argv[2]) if len(sys.argv) > 2 else 400
rockets = []
for i in range(n):
    case = {
        'spread': r.choice([0.0, 0.0, 1.0, 2.5, 5.0, 10.0, rf(0.0, 30.0), rf(0.0, 3.0), rf(80.0, 89.0)]),
        'holdrand': r.getrandbits(32),
        'forward': unit(), 'right': unit(), 'up': unit(), 'muzzle': vec(-3000, 3000),
        'psVelocity': r.choice([[0.0, 0.0, 0.0], vec(-300, 300)]),
        'fireType': r.choice([0, 1, 2, 6, 8]), 'dvar': r.choice(['none', 'false', 'true']), 'psWeapon': r.getrandbits(32), 'wpWeapon': r.getrandbits(32),
        'guided': r.choice([0, 0, 1, 3, 4, 7, 8]),
    }
    if r.random() < 0.15:
        case['forward'] = [0.0, 0.0, 0.0]
        case['right'] = [0.0, 0.0, 0.0]
        case['up'] = [0.0, 0.0, 0.0]
    if r.random() < 0.3:
        case['psWeapon'] = case['wpWeapon']
    image.write(wp, bytes(0x50))
    image.write(wpdef, bytes(0xa00))
    image.write(fake_ent, bytes(0x31c))
    image.write(fake_client, bytes(0x6000))
    image.write(rocket, bytes(0x31c))
    image.wf(wp, *case['forward'])
    image.wf(wp + 0xc, *case['right'])
    image.wf(wp + 0x18, *case['up'])
    image.wf(wp + 0x24, *case['muzzle'])
    image.w32(wp + 0x3c, case['wpWeapon'])
    image.w32(wp + 0x44, wpdef)
    image.w32(wpdef + 0x770, case['guided'])
    image.w32(fake_ent + 0x154, fake_client)
    image.wf(fake_client + 0x34, *case['psVelocity'])
    image.w32(fake_client + 0x1b8, case['psWeapon'])
    image.w32(fake_client + 0xa4, 0xffffffff)      # groundEntityNum -1: no mover
    image.w32(NUM_ENTITIES, 0x400)
    image.w32(HOLDRAND, case['holdrand'])
    state['fireType'] = case['fireType']
    if case['dvar'] == 'none':
        image.w32(KNOCKBACK_DVAR, 0)
    else:
        image.write(dvar, bytes(0x40))
        image.w32(dvar + 0x10, 1)                  # DVAR_TYPE_BOOL
        image.write(dvar + 0x18, bytes([1 if case['dvar'] == 'true' else 0]))
        image.w32(KNOCKBACK_DVAR, dvar)
    image.wf(zero_vec, 0.0, 0.0, 0.0)
    recorded.clear()
    spread_bits = struct.unpack('<I', struct.pack('<f', case['spread']))[0]
    image.call(0x652ce0, [fake_ent, case['wpWeapon'], spread_bits, wp, zero_vec, 0, zero_vec, 0])
    case['recorded'] = recorded[0]
    case['outVelocity'] = image.rbits(fake_client + 0x34, 3)
    case['holdrandAfter'] = image.r32(HOLDRAND)
    rockets.append(case)

# ---- G_FireRocket 0066f7d0 whole, its entity plumbing replaced by no-ops ----
SPAWN = 0x593230
HOOKS = {0x45c740: 0, 0x4bd5e0: 0, 0x4090a0: 0, 0x6a4790: 0, 0x4099d0: 0, 0x458190: 0, 0x48f350: 0, 0x415b40: 0}   # cdecl no-ops: nothing popped
THISCALL_SETENT = 0x4b6280     # 4b6280(this = handle, ent): callee pops one argument
DOBJ_LOOKUP = 0x459e30
AIRBURST_DVAR = 0x2421f48
fire_mode = {'on': False}
fake_dvar = image.alloc(0x40)


def hook2(uc, a, size, data):
    if not fire_mode['on']:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    ret = image.r32(sp)
    if a == SPAWN:
        uc.reg_write(UC_X86_REG_EAX, rocket)
    elif a == WEAPON_DEF:
        uc.reg_write(UC_X86_REG_EAX, wpdef)
    elif a == DOBJ_LOOKUP:
        uc.reg_write(UC_X86_REG_EAX, 0)
    elif a == THISCALL_SETENT:
        uc.reg_write(UC_X86_REG_EIP, ret)
        uc.reg_write(UC_X86_REG_ESP, sp + 8)
        return
    elif a in HOOKS:
        uc.reg_write(UC_X86_REG_EAX, 0)
    else:
        return
    uc.reg_write(UC_X86_REG_EIP, ret)
    uc.reg_write(UC_X86_REG_ESP, sp + 4)


u.hook_add(UC_HOOK_CODE, hook2)
fire_mode['on'] = True
state['full'] = True
launches = []
LEVEL = 0x2367318
for i in range(n):
    tta = r.choice([0.0, 0.0, 0.5, 1.5, -1.0])
    case = {
        'speed': r.choice([0, 1200, 600, 2400, r.randrange(1, 3000)]), 'speedUp': r.choice([0, 0, 100, r.randrange(-100, 400)]),
        'guided': r.choice([0, 0, 0, 1, 3, 4, 7, 8]), 'destabDist': r.choice([0, 0, 800, r.randrange(0, 2000)]),
        'tta': tta, 'curvature': r.choice([0.0, 0.0, 5.0, 17.5, rf(0.1, 40.0)]), 'lifetime': r.choice([0.0, 3.5, 10.0, 90.0, rf(0.0, 70.0)]),
        'destabRate': r.choice([0.0, 0.0, 0.7, rf(0.0, 2.0)]), 'airburstWeapon': r.randrange(2), 'airburstAdjust': r.choice([0.0, 12.5, rf(-30.0, 100.0)]),
        'client': r.choice([1, 1, 0]), 'lastServerTime': r.randrange(0, 900000), 'time': r.randrange(0, 900000),
        'mark': r.choice([0, 0, 500, r.randrange(1, 4000), 0xffffff00]), 'shooterFlags': r.choice([0, 0x20000, r.getrandbits(32) & 0x7ffffff]),
        'dir': r.choice([unit(), vec(-3000, 3000), [0.0, 0.0, 0.0]]), 'launch': vec(-3000, 3000), 'gunVel': r.choice([[0.0, 0.0, 0.0], vec(-300, 300)]),
        'aposBase': vec(-360, 360), 'holdrand': r.getrandbits(32),
    }
    image.write(wpdef, bytes(0xa00))
    image.write(fake_ent, bytes(0x31c))
    image.write(fake_client, bytes(0x6000))
    image.write(rocket, bytes(0x31c))
    image.w32(wpdef + 0x6c4, case['speed'])
    image.w32(wpdef + 0x6c8, case['speedUp'])
    image.w32(wpdef + 0x770, case['guided'])
    image.w32(wpdef + 0x8f8, case['destabDist'])
    image.wf(wpdef + 0x6e0, case['tta'])
    image.wf(wpdef + 0x6e4, case['curvature'])
    image.wf(wpdef + 0x6dc, case['lifetime'])
    image.wf(wpdef + 0x8f0, case['destabRate'])
    image.write(wpdef + 0x633, bytes([case['airburstWeapon']]))
    if case['client']:
        image.w32(fake_ent + 0x154, fake_client)
        image.w32(fake_client + 0x57c4, case['lastServerTime'])
        image.w32(fake_client + 0x544, case['mark'])
    image.w32(fake_ent + 0x188, case['shooterFlags'])
    image.wf(fake_ent + 0x3c, *case['aposBase'])
    image.write(fake_dvar, bytes(0x40))
    image.w32(fake_dvar + 0x10, 2)                  # DVAR_TYPE_FLOAT
    image.wf(fake_dvar + 0x18, case['airburstAdjust'])
    image.w32(AIRBURST_DVAR, fake_dvar)
    image.w32(LEVEL, case['time'])
    image.w32(HOLDRAND, case['holdrand'])
    image.wf(zero_vec, *case['launch'])
    dirv = image.alloc(16)
    gunv = image.alloc(16)
    toff = image.alloc(16)
    image.wf(dirv, *case['dir'])
    image.wf(gunv, *case['gunVel'])
    image.wf(zero_vec, *case['launch'])
    image.call(FIRE_ROCKET, [fake_ent, 0x1234, zero_vec, dirv, gunv, 0, toff])
    case['out'] = {
        'lag': image.r32(rocket + 0x250), 'launchTime': image.r32(rocket + 0x54), 'airburstTime': image.r32(rocket + 0x64),
        'airburstDist': image.r32(rocket + 0x258), 'nextthink': image.r32(rocket + 0x1a4), 'posType': image.read(rocket + 0xc, 1)[0],
        'posTime': image.r32(rocket + 0x10), 'posBase': image.rbits(rocket + 0x18, 3), 'posDelta': image.rbits(rocket + 0x24, 3),
        'aposType': image.read(rocket + 0x30, 1)[0], 'aposBase': image.rbits(rocket + 0x3c, 3), 'origin': image.rbits(rocket + 0x134, 3),
        'angles': image.rbits(rocket + 0x140, 3), 'curv': image.rbits(rocket + 0x25c, 3), 'destab': image.r32(rocket + 0x230),
        'flags': image.r32(rocket + 0x188), 'holdrand': image.r32(HOLDRAND), 'dirAfter': image.rbits(dirv, 3), 'launchAfter': image.rbits(zero_vec, 3)}
    launches.append(case)
fire_mode['on'] = False

# ---- Weapon_GrenadeLauncher_Fire 004d1850 (G_FireGrenade recorded) ----
FIRE_GRENADE = 0x5ed5b0
gl_state = {'on': False}
gl_recorded = []
fire_grenade_result = image.alloc(0x31c)


def hook3(uc, a, size, data):
    if gl_state['on'] and a == FIRE_GRENADE:
        sp = uc.reg_read(UC_X86_REG_SP) if False else uc.reg_read(UC_X86_REG_ESP)
        args = [image.r32(sp + 4 + 4 * i) for i in range(7)]
        gl_recorded.append({'start': image.rbits(args[1], 3), 'dir': image.rbits(args[2], 3), 'weapon': args[3], 'model': args[4] & 0xff,
                            'rotate': args[5], 'fuse': args[6]})
        uc.reg_write(UC_X86_REG_EAX, fire_grenade_result)
        uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)


u.hook_add(UC_HOOK_CODE, hook3)
gl_state['on'] = True
launchers = []
for i in range(n):
    case = {
        'speed': r.choice([0, 1200, 600, r.randrange(0, 2500)]), 'speedUp': r.choice([0, 100, r.randrange(-100, 400)]),
        'forward': unit(), 'muzzle': vec(-3000, 3000), 'psVelocity': r.choice([[0.0, 0.0, 0.0], vec(-300, 300)]),
        'fuse': r.randrange(0, 5000), 'aiFuse': r.randrange(0, 5000), 'delta': vec(-1500, 1500), 'client': r.choice([1, 1, 0]),
        'grenType': r.getrandbits(32), 'model': r.randrange(0, 5),
    }
    if i < 2:
        case['forward'] = [0.0, 0.0, 0.0]
    image.write(wp, bytes(0x50))
    image.write(wpdef, bytes(0xa00))
    image.write(fake_ent, bytes(0x31c))
    image.write(fake_client, bytes(0x6000))
    image.write(fire_grenade_result, bytes(0x31c))
    image.wf(wp, *case['forward'])
    image.wf(wp + 0x24, *case['muzzle'])
    image.w32(wp + 0x44, wpdef)
    image.w32(wpdef + 0x6c4, case['speed'])
    image.w32(wpdef + 0x6c8, case['speedUp'])
    image.w32(wpdef + 0x54c, case['fuse'])
    image.w32(wpdef + 0x550, case['aiFuse'])
    if case['client']:
        image.w32(fake_ent + 0x154, fake_client)
        image.wf(fake_client + 0x34, *case['psVelocity'])
        image.w32(fake_client + 0xa4, 0xffffffff)
        image.w32(fake_client + 0xfc, 0)
    image.w32(NUM_ENTITIES, 0x400)
    image.wf(fire_grenade_result + 0x24, *case['delta'])
    image.w32(fire_grenade_result + 0x250, 0)
    gl_recorded.clear()
    image.call(0x4d1850, [fake_ent, case['grenType'], case['model'], wp, 0])
    case['recorded'] = gl_recorded[0]
    case['outDelta'] = image.rbits(fire_grenade_result + 0x24, 3)
    case['outFlags'] = image.r32(fire_grenade_result + 0x188)
    launchers.append(case)
gl_state['on'] = False

out = {'rockets': rockets, 'launches': launches, 'launchers': launchers}
if len(sys.argv) > 4 and sys.argv[3] == '--merge':
    with gzip.open(sys.argv[4], 'rt') as f:
        merged = json.load(f)
    merged.update(out)
    out = merged
with gzip.open(sys.argv[1], 'wt') as f:
    json.dump(out, f, separators=(',', ':'))
print('retail rocket launch cases', len(rockets))
