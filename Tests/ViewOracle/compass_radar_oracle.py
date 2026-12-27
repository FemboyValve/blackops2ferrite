"""Compass radar oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python compass_radar_oracle.py [out.g.cs] [sweep-cases] [update-cases]
Writes Source/BlackOps2CSharp/Client/T6CompassRadarOracle.g.cs, replayed by the HUD suite `compass-radar-oracle`
(`BlackOps2CSharpTests hud <install> mp_raid compass-radar-oracle`).

Two routines run whole:
  * 0087f920 LUIElement_Compass_RadarEffects (the radar sweep draw) on random element / cgame / dvar states. The image's
    own code runs for the spectator test 0065cd80, the scrambler alpha 006a5620, the line margin 00878e20 and
    Dvar_GetFloat 005be6f0 (fake dvars). Replaced: 004cff80 CG_IsRadarJammed (the case's jam flag; the replay jams through
    cg.inKillCam); 005184a0 Demo_IsShoutcastMode (false: the port plays no demo); 005820b0 / 005c9a30 (the rotated / plain
    draw: their arguments are the row's result).
  * 00483af0 CG_CompassUpdateRadar (the radar clock and the three ping routines 00604da0 / 0047eaa0 / 00798f30 with the
    margin 00798320, CG_GetEntity 0069d870, CG_CopyPerks 007b6470, cgArray clientNum 00638280, Dvar_GetInt 00441060) on
    random clock / player / turret states. Replaced: 0055ec10 CG_PlaySound (recorded: the count and the entity); 0057e110
    BG_GetWeaponPerks (ORs the row's weapon perks in; the replay's WeaponPerksOverride does the same). The vehicle entries
    stay zeroed (entity 0, never a vehicle), as the port's model holds them.
The constructor statics 02530fcc / 0107b760 ((float)sqrt(2.0), 00b4f1e0 / 00b4df80) are written as the CRT would.
"""
import math, os, random, struct, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from t6mp_image import T6mpImage, SENTINEL
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_EDI

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Client',
                                                         'T6CompassRadarOracle.g.cs')
SWEEP_CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 500
UPDATE_CASES = int(sys.argv[3]) if len(sys.argv) > 3 else 260
PICKED = 4          # clients / turrets with a random state per update case (the rest: invalid clients, zeroed turrets)

image = image_ = T6mpImage()
u = image.uc
CG = image.alloc(0x90000)
SNAP = image.alloc(0xc00)
ELEMENT = image.alloc(0x100)
ENTITIES = image.alloc(0x400 * 0x380)
image.w32(0x113f18c, CG)
image.w32(0x1140878, ENTITIES)


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


SQRT2 = f32(math.sqrt(2.0))
image.wf(0x2530fcc, SQRT2)
image.wf(0x107b760, SQRT2)


def int_dvar(value):
    d = image.alloc(0x60)
    image.w32(d + 0x10, 6)
    image.w32(d + 0x18, value)
    return d


FLOAT_DVARS = {  # pointer: name (checked against the registrations 004ad984.. / 004adafa.. / 004ae1ce)
    0x1079d78: 'compassMaxRange', 0x1079e04: 'compassRadarLineThickness', 0x1079d50: 'cg_hudMapRadarLineThickness',
    0x1079d1c: 'compassRadarUpdateFastTime', 0x1079d38: 'compassRadarUpdateTime',
    0x1079e1c: 'compassLocalRadarUpdateTime', 0x1079d10: 'compassLocalRadarRadius',
}
DV = {}
for pointer in FLOAT_DVARS:
    DV[pointer] = image.fake_dvar(2, 1.0)
    image.w32(pointer, DV[pointer])
DV_MAXCLIENTS = int_dvar(18)
image.w32(0x25e456c, DV_MAXCLIENTS)
image.w32(0x2562bc0, int_dvar(0))           # dedicated
RADARLINE = 0x5100
SWEEP_SOUND = 0x6200
image.w32(0x11406f4, RADARLINE)
image.w32(0x1140674, SWEEP_SOUND)

state = {}


def ret(uc, value=None):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if value is not None:
        uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)


def arg(uc, n):
    return image.r32(uc.reg_read(UC_X86_REG_ESP) + 4 + 4 * n)


def hook(uc, address, size, data):
    if address == 0x4cff80:
        ret(uc, state['jam'])
    elif address == 0x5184a0:
        ret(uc, 0)
    elif address in (0x5820b0, 0x5c9a30):
        state['draw'] = (1 if address == 0x5820b0 else 2,
                         [arg(uc, i) for i in range(15 if address == 0x5820b0 else 12)])
        ret(uc)
    elif address == 0x55ec10:
        state['sounds'].append((arg(uc, 0), arg(uc, 1), arg(uc, 2), arg(uc, 5), arg(uc, 6)))
        ret(uc)
    elif address == 0x57e110:
        weapon, perks = arg(uc, 0), arg(uc, 1)
        w0, w1 = state['weapon_perks'][weapon]
        image.w32(perks, image.r32(perks) | w0)
        image.w32(perks + 4, image.r32(perks + 4) | w1)
        ret(uc)
    elif address == 0x4ecfd0:
        raise RuntimeError('Com_Error reached')


for a in (0x4cff80, 0x5184a0, 0x5820b0, 0x5c9a30, 0x55ec10, 0x57e110, 0x4ecfd0):
    u.hook_add(UC_HOOK_CODE, hook, begin=a, end=a)

r = random.Random(20261011)


def rf(lo, hi):
    return f32(r.uniform(lo, hi))


def pick(*choices):
    return r.choice(choices)


def set_dvar(pointer, value):
    image.wf(DV[pointer] + 0x18, value)


def common_cg(row, north, upper_left, world_size):
    image.wf(CG + 0x6983c, *north)
    image.wf(CG + 0x6984c, *upper_left)
    image.wf(CG + 0x69854, *world_size)


# ---------------------------------------------------------------------------------------------------------------------
# 0087f920: the sweep draw
# ---------------------------------------------------------------------------------------------------------------------
sweep_rows = []
for n in range(SWEEP_CASES):
    image.write(CG, bytes(0x90000))
    image.write(SNAP, bytes(0xc00))
    image.w32(CG + 0x28, SNAP)
    compass_type = pick(0, 0, 1, 1, 2)
    cg_client = r.randrange(18)
    spectator = 1 if r.random() < 0.15 else 0
    team = 9 if spectator else pick(0, 1, 2, 3)
    left, top = rf(-50, 600), rf(-50, 400)
    width, height = rf(80, 400), rf(80, 400)
    rect = [left, top, f32(left + width), f32(top + height)]
    color = [rf(0, 1), rf(0, 1), rf(0, 1), pick(rf(0, 1), f32(1.0), f32(0.0) if r.random() < 0.1 else f32(0.5))]
    alpha = pick(f32(1.0), rf(0, 1))
    scrambler = 0.0 if r.random() < 0.8 else rf(0, 1.2)
    jam = 1 if r.random() < 0.05 else 0
    spy = pick(0, 1, 1, 1, 2)
    progress = pick(rf(0, 1), f32(0.0), f32(1.0), rf(0, 1))
    north = [rf(-1, 1), rf(-1, 1)]
    upper_left = [rf(-9000, -1000), rf(1000, 9000)]
    world_size = [rf(2000, 16000), rf(2000, 16000)]
    view = [rf(-6000, 6000), rf(-6000, 6000)]
    yaw, north_yaw = rf(-360, 360), rf(-180, 180)
    dv_range = pick(f32(2500.0), rf(400, 4000))
    dv_line = pick(f32(0.4), rf(0.01, 2))
    dv_hud = pick(f32(0.15), rf(0.01, 2), f32(0.0), rf(-1, 0))

    image.w32(CG, cg_client)
    image.w32(CG + 0x69a60 + cg_client * 0x808 + 0x2c, team)
    image.wf(CG + 0x81e54, scrambler)
    image.w32(CG + 0x48550, spy)
    image.wf(CG + 0x698cc, progress)
    common_cg(n, north, upper_left, world_size)
    image.wf(CG + 0x4d8c4, *view)
    image.wf(CG + 0x648f4, yaw)
    image.wf(CG + 0x69838, north_yaw)
    image.wf(ELEMENT + 0x24, *rect)
    image.wf(ELEMENT + 0x48, *color)
    set_dvar(0x1079d78, dv_range)
    set_dvar(0x1079e04, dv_line)
    set_dvar(0x1079d50, dv_hud)
    state.update(jam=jam, draw=(0, None))
    image.call(0x87f920, [0, compass_type, 0x1234, bits(alpha), 0x99], regs={'edi': ELEMENT})

    row = [compass_type, cg_client, team] + [bits(x) for x in rect + color + [alpha, scrambler]] + [jam, spy]
    row += [bits(x) for x in [progress] + north + upper_left + world_size + view + [yaw, north_yaw, dv_range, dv_line,
                                                                                      dv_hud]]
    kind, a = state['draw']
    if kind == 1:
        element, root, x0, y0, x1, y1, red, green, blue, al, material, px, py, angle, L = a
        assert element == ELEMENT and root == 0x1234 and L == 0x99 and material == RADARLINE
        row += [1, x0, y0, x1, y1, red, green, blue, al, px, py, angle]
    elif kind == 2:
        element, root, x0, y0, x1, y1, red, green, blue, al, material, L = a
        assert element == ELEMENT and root == 0x1234 and L == 0x99 and material == RADARLINE
        row += [2, x0, y0, x1, y1, red, green, blue, al, 0, 0, 0]
    else:
        row += [0] * 12
    sweep_rows.append(row)

# ---------------------------------------------------------------------------------------------------------------------
# 00483af0: the radar clock and the pings
# ---------------------------------------------------------------------------------------------------------------------
ACTORS, TURRETS, VEHICLES = 0x107a620, 0x1079ea0, 0x107a320


def frac(x):
    return x - math.floor(x)


def line_at(north, upper_left, world_size, margin, p):
    return upper_left[0] * north[1] - upper_left[1] * north[0] + (margin * 2 + world_size[0]) * p - margin


def point_near(north, upper_left, world_size, margin, p0, p1, local_pos, r0, r1):
    """A position that the sweep (p0 -> p1) or the local ring (r0 -> r1) may have passed, or a random one."""
    how = r.random()
    if how < 0.4:
        t = r.uniform(line_at(north, upper_left, world_size, margin, p0), line_at(north, upper_left, world_size, margin, p1))
        t += r.uniform(-50, 50)
        nn = north[0] * north[0] + north[1] * north[1]
        s = r.uniform(-3000, 3000)
        return [f32(t * north[1] / nn + s * north[0]), f32(-t * north[0] / nn + s * north[1])]
    if how < 0.7:
        d = r.uniform(min(r0, r1) - 30, max(r0, r1) + 30)
        a = r.uniform(0, 2 * math.pi)
        return [f32(local_pos[0] + d * math.cos(a)), f32(local_pos[1] + d * math.sin(a))]
    return [rf(-9000, 9000), rf(-9000, 9000)]


update_rows = []
for n in range(UPDATE_CASES):
    image.write(CG, bytes(0x90000))
    image.write(SNAP, bytes(0xc00))
    image.write(ENTITIES, bytes(18 * 0x380))
    image.write(ACTORS, bytes(18 * 0x54))
    image.write(TURRETS, bytes(32 * 0x24))
    image.write(VEHICLES, bytes(16 * 0x20))
    image.w32(CG + 0x28, SNAP)
    cg_client = r.randrange(18)
    local_client = cg_client if r.random() < 0.8 else r.randrange(18)
    local_team = pick(0, 1, 2, 2, 3)
    spy = pick(0, 1, 1, 2, 3)
    sat = pick(0, 0, 0, 1, 2)
    has_local = pick(0, 0, 1)
    progress = pick(rf(0, 1), f32(0.0), f32(1.0), rf(0.9, 1), rf(0, 0.1))
    local_progress = pick(rf(0, 1), f32(0.0), rf(0.9, 1))
    frametime = pick(0, 16, 33, 50, r.randrange(0, 4000), -0 if r.random() < 0.5 else 1)
    time = pick(r.randrange(1600, 900000), r.randrange(0, 1600))
    radar_type0 = r.randrange(0, 4)
    north = [rf(-1, 1), rf(-1, 1)]
    if abs(north[0]) + abs(north[1]) < 0.05:
        north = [f32(0.0), f32(1.0)]
    upper_left = [rf(-9000, -1000), rf(1000, 9000)]
    world_size = [rf(2000, 16000), rf(2000, 16000)]
    local_pos = [rf(-5000, 5000), rf(-5000, 5000)]
    dv = {0x1079d78: pick(f32(2500.0), rf(400, 4000)), 0x1079e04: pick(f32(0.4), rf(0.01, 2)),
          0x1079d50: pick(f32(0.15), rf(0.01, 2)), 0x1079d1c: pick(f32(2.0), rf(0.05, 6)),
          0x1079d38: pick(f32(4.0), rf(0.05, 8)), 0x1079e1c: pick(f32(2.25), rf(0.05, 6)),
          0x1079d10: pick(f32(700.0), rf(100, 4000))}
    max_clients = pick(18, 18, r.randrange(1, 19))
    margin = 0.5 * max(SQRT2 * dv[0x1079d78] + dv[0x1079e04] * dv[0x1079d78], dv[0x1079d50] * world_size[0])
    t = dv[0x1079d1c] if (sat or spy) == 2 else dv[0x1079d38]
    p1 = frac(progress + frametime / (t * 1000.0)) if (spy or sat) else 0.0
    l1 = frac(local_progress + frametime / (dv[0x1079e1c] * 1000.0)) if has_local else 0.0
    r0, r1 = dv[0x1079d10] * local_progress, dv[0x1079d10] * l1

    image.w32(CG, cg_client)
    image.w32(SNAP + 0x1b0, local_client)
    image.w32(CG + 0x48088, frametime)
    image.w32(CG + 0x4808c, time)
    image.w32(CG + 0x48550, spy)
    image.w32(CG + 0x48554, sat)
    image.w32(CG + 0x81e40, has_local)
    image.wf(CG + 0x698cc, progress)
    image.w32(CG + 0x698d4, radar_type0)
    image.wf(CG + 0x81e4c, local_progress)
    image.wf(CG + 0x81e44, *local_pos)
    common_cg(n, north, upper_left, world_size)
    for pointer, value in dv.items():
        set_dvar(pointer, value)
    image.w32(DV_MAXCLIENTS + 0x18, max_clients)
    image.w32(CG + 0x69a60 + local_client * 0x808, 1)
    image.w32(CG + 0x69a60 + local_client * 0x808 + 0x2c, local_team)

    clients = r.sample([c for c in range(18) if c != local_client], PICKED - 1) + [pick(local_client, r.randrange(18))]
    clients = list(dict.fromkeys(clients))
    while len(clients) < PICKED:
        clients.append(next(c for c in range(18) if c not in clients))
    weapon_perks = {}
    crow = []
    for c in clients:
        valid = 1 if c == local_client or r.random() < 0.85 else 0
        cteam = local_team if c == local_client else pick(0, 1, 2, 3, local_team)
        perks = [pick(0, 1 << 27, r.getrandbits(32)), pick(0, 1 << 9, r.getrandbits(32))]
        ent_flags = pick(0, 2, 2, 6)
        etype = pick(1, 1, 1, 0, 14)
        eflags = pick(0, 0, 0x40000)
        weapon = r.randrange(1, 255)
        wperks = [pick(0, 0, 1 << 27, r.getrandbits(32)), pick(0, 0, 1 << 9, r.getrandbits(32))]
        weapon_perks[weapon] = wperks
        last_update = pick(time, time - r.randrange(0, 1500), time - r.randrange(0, 1500), time - r.randrange(1500, 3000),
                           time + r.randrange(1, 500), 0, time - 1500)
        last_pos = point_near(north, upper_left, world_size, margin, progress, p1, local_pos, r0, r1)
        enemy_pos = [rf(-9000, 9000), rf(-9000, 9000)]
        fade = r.randrange(0, 900000)
        aflags = r.randrange(0, 256) & pick(0xff, 0xfd)
        if c == local_client:
            image.w32(CG + 0x69a60 + c * 0x808, valid)
        else:
            image.w32(CG + 0x69a60 + c * 0x808, valid)
            image.w32(CG + 0x69a60 + c * 0x808 + 0x2c, cteam)
        image.w32(CG + 0x69a60 + c * 0x808 + 0x6c, perks[0])
        image.w32(CG + 0x69a60 + c * 0x808 + 0x70, perks[1])
        ent = ENTITIES + c * 0x380
        image.w32(ent + 0x378, ent_flags)
        image.write(ent + 0x2b4, struct.pack('<h', etype))
        image.w32(ent + 0x1e0, eflags)
        image.w32(ent + 0x2c0, weapon)
        actor = ACTORS + c * 0x54
        image.w32(actor, last_update)
        image.wf(actor + 4, *last_pos)
        image.wf(actor + 0xc, *enemy_pos)
        image.w32(actor + 0x30, fade)
        image.w32(actor + 0x40, r.getrandbits(32))
        image.w32(actor + 0x44, r.getrandbits(32))
        image.write(actor + 0x48, bytes([aflags]))
        crow.append([c, valid, image.r32(CG + 0x69a60 + c * 0x808 + 0x2c), perks[0], perks[1], ent_flags, etype & 0xffff,
                     eflags, weapon, wperks[0], wperks[1], last_update, bits(last_pos[0]), bits(last_pos[1]),
                     bits(enemy_pos[0]), bits(enemy_pos[1]), fade, image.r32(actor + 0x40), image.r32(actor + 0x44),
                     aflags])
    turrets = r.sample(range(32), PICKED)
    trow = []
    for i in turrets:
        tteam = pick(0, 1, 2, 3, local_team)
        last_update = pick(time, time - r.randrange(0, 1500), time - r.randrange(1500, 3000), time + r.randrange(1, 500), 0)
        pos = point_near(north, upper_left, world_size, margin, progress, p1, local_pos, r0, r1)
        ping = r.randrange(0, 900000)
        entry = TURRETS + i * 0x24
        image.w32(entry, r.randrange(0, 0x3ff))
        image.w32(entry + 4, last_update)
        image.w32(entry + 8, ping)
        image.wf(entry + 0xc, *pos)
        image.w32(entry + 0x18, tteam)
        image.write(entry + 0x20, bytes([r.randrange(0, 2)]))
        trow.append([i, image.r32(entry), last_update, ping, bits(pos[0]), bits(pos[1]), tteam, image.read(entry + 0x20, 1)[0]])
    # entity 0 (the zeroed vehicle entries' entity) is never a vehicle
    if image.read(ENTITIES + 0x2b4, 2) == struct.pack('<h', 14):
        image.write(ENTITIES + 0x2b4, struct.pack('<h', 1))
        for row_ in crow:
            if row_[0] == 0:
                row_[6] = 1
    state.update(sounds=[], weapon_perks=weapon_perks)
    image.call(0x483af0, [0])

    row = [cg_client, local_client, local_team, spy, sat, has_local, bits(progress), bits(local_progress),
           frametime & 0xffffffff, time & 0xffffffff, radar_type0] + [bits(x) for x in north + upper_left + world_size + local_pos]
    row += [bits(dv[p]) for p in sorted(dv)] + [max_clients]
    for c in crow:
        row += c
    for t_ in trow:
        row += t_
    # results
    row += [image.r32(CG + 0x698cc), image.r32(CG + 0x698d4), image.r32(CG + 0x81e4c)]
    sounds = state['sounds']
    for s in sounds:
        assert s[0] == 0 and s[2] == 0 and s[3] == bits(1.0) and s[4] == SWEEP_SOUND, s
    row += [len(sounds), sounds[0][1] if sounds else 0]
    for c in clients:
        actor = ACTORS + c * 0x54
        row += [image.r32(actor), image.r32(actor + 0xc), image.r32(actor + 0x10), image.r32(actor + 0x30),
                image.r32(actor + 0x40), image.r32(actor + 0x44), image.read(actor + 0x48, 1)[0]]
    others_changed = 0
    for c in range(18):
        if c not in clients:
            actor = ACTORS + c * 0x54
            raw = image.read(actor, 0x54)
            if raw != bytes(0x54):
                others_changed |= 1 << c
    row += [others_changed]
    enemy_mask, other_ping, other_update = 0, 0, 0
    for i in range(32):
        entry = TURRETS + i * 0x24
        if image.read(entry + 0x20, 1)[0]:
            enemy_mask |= 1 << i
        if i not in turrets:
            other_ping |= image.r32(entry + 8)
            other_update |= image.r32(entry + 4)
    row += [enemy_mask, other_ping, other_update]
    for i in turrets:
        entry = TURRETS + i * 0x24
        row += [image.r32(entry + 4), image.r32(entry + 8)]
    update_rows.append(row)


def emit(f, name, rows):
    f.write('    const int %sRow = %d;\n\n' % (name, len(rows[0])))
    f.write('    static readonly uint[] %s =\n    [\n' % name)
    for row in rows:
        assert len(row) == len(rows[0])
        f.write('        ' + ' '.join('0x%x,' % (v & 0xffffffff) for v in row) + '\n')
    f.write('    ];\n\n')


with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/ViewOracle/compass_radar_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal static partial class T6CompassRadarTests\n{\n')
    f.write('    const int OraclePicked = %d;\n\n' % PICKED)
    emit(f, 'SweepOracle', sweep_rows)
    emit(f, 'UpdateOracle', update_rows)
    f.write('}\n')

rot = sum(1 for x in sweep_rows if x[len(x) - 12] == 1)
flat = sum(1 for x in sweep_rows if x[len(x) - 12] == 2)
print('wrote', OUT)
print('sweep: %d cases, %d rotated, %d full-map, %d not drawn' % (len(sweep_rows), rot, flat, len(sweep_rows) - rot - flat))
U = len(update_rows[0])
print('update: %d cases' % len(update_rows))
