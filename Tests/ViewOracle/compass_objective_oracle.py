"""Compass objective icon oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python compass_objective_oracle.py [out.g.cs] [case-count]
Writes Source/BlackOps2CSharp/Client/T6CompassObjectiveOracle.g.cs, replayed by the HUD suite `compass-objective-oracle`
(`BlackOps2CSharpTests hud <install> mp_raid compass-objective-oracle`).

Runs t6mp's 004b4690 (the objective worker LUIElement_Compass_Objectives 0087adf0 calls) whole on random cgame / element /
objective / map-info states. The image's own code runs for the map-info accessors (006e8860, 004dc4a0, 006fdc30, 006100b0,
00587e00, 0043d4f0, 0057a7a0, 00579310, 004228a0), the configstring copy 00424610, LUI_WorldPosToCompass 00878b60, the
objective size 00878d50, the colour-blind test 00878fc0, the spectator test 0065cd80, the scrambler alpha 006a5620,
Dvar_GetFloat 005be6f0 / Dvar_GetUnpackedColor 006d7850 (over fake dvars), SessionModeIsMode 0064a740 and
AngleNormalize360 0062c920. Replaced, with what the port's replay sets up the same way:
  * 006c2a00 CG_FadeCompass: 1.0 (the replay's hud_enable / cg.drawHud give the port 1.0 too);
  * 004cff80 CG_IsRadarJammed: the case's jam flag (the replay: cg.inKillCam, no global scrambler);
  * 005184a0 Demo_IsShoutcastMode: false (the port plays no demo);
  * 00535ca0 the profile's PROFILE_SHOUTCASTER_MAP_ICON_COLORS (setting 0x61): 0 (the replay checks the port's profile
    gives 0 too);
  * 0063c1d0 the configstring getter: the case's string for 0x82a + icon, "" otherwise;
  * 00734000 Material_RegisterHandle: a handle per name in NAMES (the replay: the zone's material of that name);
  * 0069d870 CG_GetEntity: the case's centity (pose.origin +0x2c, pose.angles +0x38, flags +0x378);
  * 0057af10 the yaw vector: (cos, sin) of the float yaw * (float)(pi / 180), each a double rounded to float (the port's
    rule for x87 fsincos, LUIX_CompassPlayerYawVector);
  * 0040aa70 the faction colour: recorded as a stop (the port traps: s_factionData is not modelled);
  * 005ace00 the rotated draw: its arguments are the case's result.
"""
import math, os, random, struct, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from t6mp_image import T6mpImage, SENTINEL
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Client',
                                                         'T6CompassObjectiveOracle.g.cs')
CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 600

# material names the cases use (all registered by the MP zones the replay loads)
NAMES = ['compass_supply_drop_green', 'compass_supply_drop_red', 'compass_supply_drop_white', 'compassping_friendly_mp',
         'compass_sg_white', 'remotemissile_target']
HANDLE = 0x5000

image = T6mpImage()
u = image.uc
CG_ARRAY = 0x113f18c
WORKER = 0x4b4690
CG = image.alloc(0x90000)
SNAP = image.alloc(0xc00)
ELEMENT = image.alloc(0x100)
ENTITIES = image.alloc(0x3ff * 0x380)
STRINGS = image.alloc(0x400)
image.w32(CG_ARRAY, CG)
image.w32(CG + 0x28, SNAP)
for i, name in enumerate(NAMES):
    image.write(STRINGS + 0x40 * i, name.encode() + b'\0')
EMPTY = STRINGS + 0x3f0
image.write(EMPTY, b'\0')
DV_RANGE, DV_WIDTH, DV_HEIGHT = image.fake_dvar(2, 1.0), image.fake_dvar(2, 1.0), image.fake_dvar(2, 1.0)
DV_MY, DV_ENEMY = image.alloc(0x60), image.alloc(0x60)
for d in (DV_MY, DV_ENEMY):
    image.w32(d + 0x10, 9)                     # DVAR_TYPE_COLOR
image.w32(0x1079d78, DV_RANGE)
image.w32(0x1079dec, DV_WIDTH)
image.w32(0x1079dfc, DV_HEIGHT)
image.w32(0x1140a0c, DV_MY)
image.w32(0x10ac1a4, DV_ENEMY)
image.w32(0x1140718, HANDLE + 2 * 0x10)       # compass_supply_drop_white
image.w32(0x114071c, HANDLE + 0 * 0x10)       # compass_supply_drop_green
image.w32(0x1140720, HANDLE + 1 * 0x10)       # compass_supply_drop_red
assert image.r32(0x113f610) == 0              # cgMedia.objectiveMaterials[0]: never registered
image.write(0x6c2a00, b'\xd9\xe8\xc3')        # CG_FadeCompass: fld1; ret

state = {}


def ret(uc, value=None):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if value is not None:
        uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)


def arg(uc, n):
    return image.r32(uc.reg_read(UC_X86_REG_ESP) + 4 + 4 * n)


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def cstring(address):
    out = bytearray()
    while True:
        c = image.read(address + len(out), 1)[0]
        if c == 0:
            return out.decode('latin1')
        out.append(c)


def hook(uc, address, size, data):
    if address == 0x4cff80:
        ret(uc, state['jam'])
    elif address in (0x5184a0, 0x535ca0):
        ret(uc, 0)
    elif address == 0x63c1d0:
        index = arg(uc, 0)
        ret(uc, STRINGS + 0x40 * state['cs_name'] if state['cs_name'] >= 0 and index == 0x82a + state['icon'] else EMPTY)
    elif address == 0x734000:
        name = cstring(arg(uc, 0))
        ret(uc, HANDLE + 0x10 * NAMES.index(name))
    elif address == 0x69d870:
        state['entity_reads'] += 1
        ret(uc, ENTITIES + arg(uc, 1) * 0x380)
    elif address == 0x57af10:
        cg, out = arg(uc, 0), arg(uc, 1)
        angle = f32(image.rf(cg + 0x648f4)[0] * f32(0.01745329238474369))
        image.wf(out, f32(math.cos(angle)), f32(math.sin(angle)))
        ret(uc)
    elif address == 0x40aa70:
        state['result'] = (2, image.r32(uc.reg_read(UC_X86_REG_ESP)))
        uc.reg_write(UC_X86_REG_EIP, SENTINEL)
    elif address == 0x5ace00:
        sp = uc.reg_read(UC_X86_REG_ESP)
        a = [image.r32(sp + 4 + 4 * i) for i in range(13)]
        state['result'] = (1, a)
        ret(uc)


for a in (0x4cff80, 0x5184a0, 0x535ca0, 0x63c1d0, 0x734000, 0x69d870, 0x57af10, 0x40aa70, 0x5ace00):
    u.hook_add(UC_HOOK_CODE, hook, begin=a, end=a)

r = random.Random(20261011)


def rf(lo, hi):
    return f32(r.uniform(lo, hi))


def pick(*choices):
    return r.choice(choices)


cases = []
for n in range(CASES):
    kind = n % 10
    compass_type = pick(0, 0, 1)
    slot = pick(0, 0, 0, 1)
    stencil = pick(0, 0, 1)
    client = pick(0, 1)
    index = r.randrange(32)
    left, top = rf(-50, 600), rf(-50, 400)
    width = rf(80, 400) if r.random() > 0.03 else rf(-50, 0)
    height = rf(80, 400) if r.random() > 0.03 else rf(-50, 0)
    rect = [left, top, f32(left + width), f32(top + height)]
    color = [rf(0, 1) for _ in range(4)]
    view = [rf(-3000, 3000), rf(-3000, 3000), rf(-100, 400)]
    near = r.random() < 0.6
    origin = [f32(view[0] + r.uniform(-1800, 1800)), f32(view[1] + r.uniform(-1800, 1800)), rf(-100, 500)] if near \
        else [rf(-8000, 8000), rf(-8000, 8000), rf(-100, 500)]
    ent_num = pick(0x3ff, 0x3ff, r.randrange(0, 0x3ff))
    size = [0.0, 0.0] if r.random() < 0.7 else [pick(0.0, rf(50, 900)), pick(0.0, rf(50, 900))]
    icon = pick(0, 0, r.randrange(1, 256), 300)
    cs_name = pick(-1, r.randrange(len(NAMES))) if 1 <= icon <= 255 else -1
    owner = r.randrange(0, 18)
    team = pick(0, 1, 2, 3)
    infos = []
    for s in range(2):
        name = (r.randrange(1, len(NAMES) + 1) if r.random() < 0.75 else 0) if kind != 0 else 0
        if kind in (1, 2) and s == slot:
            name = 1 + pick(0, 1)                  # supply drops: the colour-blind swap
        icon_size = 0.0 if r.random() < 0.8 else rf(4, 40)
        flags = r.randrange(0, 64)
        if stencil:
            flags |= 0x20 if r.random() < 0.9 else 0
        else:
            flags &= ~0x20 if r.random() < 0.9 else 0xff
        infos.append((name, icon_size, flags))
    cg_client = r.randrange(0, 18)
    ps_client = cg_client if r.random() < 0.6 else r.randrange(0, 18)
    local_valid = 1 if r.random() < 0.9 else 0
    local_team = pick(0, 1, 2, 3)
    viewer_team = local_team if cg_client == ps_client else pick(0, 1, 2, 9)
    if kind == 3:
        viewer_team = 9                            # a spectator: the full map's fallback slot and colours
        if cg_client == ps_client:
            local_team = 9
    yaw = rf(-360, 360)
    north = [rf(-1, 1), rf(-1, 1)]
    upper_left = [rf(-9000, -1000), rf(1000, 9000)]
    world_size = [rf(2000, 16000), rf(2000, 16000)]
    color_blind = pick(0, 1) if kind not in (1, 2) else 1
    scrambler = 0.0 if r.random() < 0.8 else rf(0, 1.2)
    jam = 1 if r.random() < 0.05 else 0
    dv_range = pick(f32(2500.0), rf(400, 4000), f32(2048.0))
    dv_width, dv_height = pick(f32(15.0), rf(5, 40)), pick(f32(15.0), rf(5, 40))
    my_alt, enemy_alt = r.getrandbits(32), r.getrandbits(32)
    ent_origin = [rf(-6000, 6000), rf(-6000, 6000), rf(-100, 500)]
    ent_angles = [rf(-90, 90), rf(-360, 360), rf(-30, 30)]
    ent_flags = pick(0, 2, 2, 6)

    # the image's memory
    image.write(CG, bytes(0x90000))
    image.write(SNAP, bytes(0xc00))
    image.w32(CG + 0x28, SNAP)
    image.w32(CG, cg_client)
    image.w32(SNAP + 0x1b0, ps_client)
    image.wf(CG + 0x4d8c4, *view)
    image.wf(CG + 0x648f4, yaw)
    image.wf(CG + 0x6983c, *north)
    image.wf(CG + 0x6984c, *upper_left)
    image.wf(CG + 0x69854, *world_size)
    image.write(CG + 0x686d4, bytes([color_blind]))
    image.wf(CG + 0x81e54, scrambler)
    for c in range(18):
        image.w32(CG + 0x69a60 + c * 0x808, 1)
        image.w32(CG + 0x69a60 + c * 0x808 + 0x2c, r.randrange(0, 4))
    image.w32(CG + 0x69a60 + ps_client * 0x808, local_valid)
    image.w32(CG + 0x69a60 + ps_client * 0x808 + 0x2c, local_team)
    image.w32(CG + 0x69a60 + cg_client * 0x808 + 0x2c, viewer_team)
    if cg_client == ps_client:
        image.w32(CG + 0x69a60 + ps_client * 0x808, local_valid)
    bank = index + (32 if client else 0)
    objective = (CG + 0x68f60 + index * 0x30) if client else (SNAP + 0x5fc + index * 0x30)
    image.w32(objective, 1)
    image.wf(objective + 4, *origin)
    image.write(objective + 0x10, struct.pack('<h', ent_num))
    image.wf(objective + 0x14, *size)
    image.w32(objective + 0x1c, icon)
    image.write(objective + 0x20, struct.pack('<h', owner))
    image.write(objective + 0x2e, bytes([team]))
    for s, (name, icon_size, flags) in enumerate(infos):
        info = CG + 0x68960 + (bank * 2 + s) * 12
        image.w32(info, HANDLE + 0x10 * (name - 1) if name else 0)
        image.wf(info + 4, icon_size)
        image.write(info + 8, bytes([flags]))
    image.wf(ELEMENT + 0x24, *rect)
    image.wf(ELEMENT + 0x48, *color)
    image.wf(DV_RANGE + 0x18, dv_range)
    image.wf(DV_WIDTH + 0x18, dv_width)
    image.wf(DV_HEIGHT + 0x18, dv_height)
    image.w32(DV_MY + 0x18, my_alt)
    image.w32(DV_ENEMY + 0x18, enemy_alt)
    cent = ENTITIES + (ent_num if ent_num < 0x3ff else 0) * 0x380
    image.write(cent, bytes(0x380))
    image.wf(cent + 0x2c, *ent_origin)
    image.wf(cent + 0x38, *ent_angles)
    image.w32(cent + 0x378, ent_flags)
    state.update(jam=jam, icon=icon, cs_name=cs_name, result=(0, None), entity_reads=0)
    image.call(WORKER, [0, CG, slot, ELEMENT, 0x1234, bits(1.0), 0x99, objective, compass_type, stencil, client])

    row = [compass_type, slot, stencil, client, index] + [bits(x) for x in rect + color + origin]
    row += [ent_num, bits(size[0]), bits(size[1]), icon & 0xffffffff, owner, team]
    for name, icon_size, flags in infos:
        row += [name, bits(icon_size), flags]
    row += [cg_client, ps_client, local_valid, local_team, viewer_team]
    row += [bits(x) for x in view + [yaw] + north + upper_left + world_size]
    row += [color_blind, bits(scrambler), jam, bits(dv_range), bits(dv_width), bits(dv_height), my_alt, enemy_alt]
    row += [bits(x) for x in ent_origin + ent_angles] + [ent_flags, cs_name + 1]
    kind_out, payload = state['result']
    if kind_out == 1:
        element, root, left_, top_, right_, bottom_, red, green, blue, alpha, material, angle, L = payload
        assert element == ELEMENT and root == 0x1234 and L == 0x99
        row += [1, (material - HANDLE) // 0x10 + 1 if material else 0, left_, top_, right_, bottom_, red, green, blue,
                alpha, angle]
    elif kind_out == 2:
        row += [2, payload] + [0] * 9
    else:
        row += [0] * 11
    cases.append(row)

ROW = len(cases[0])
with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/ViewOracle/compass_objective_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal static partial class T6CompassObjectiveTests\n{\n')
    f.write('    static readonly string[] OracleMaterialNames = [%s];\n\n' % ', '.join('"%s"' % x for x in NAMES))
    f.write('    const int OracleRow = %d;\n\n' % ROW)
    f.write('    static readonly uint[] Oracle =\n    [\n')
    for row in cases:
        f.write('        ' + ' '.join('0x%x,' % (v & 0xffffffff) for v in row) + '\n')
    f.write('    ];\n}\n')
drawn = sum(1 for c in cases if c[ROW - 11] == 1)
traps = sum(1 for c in cases if c[ROW - 11] == 2)
print('wrote', OUT, len(cases), 'cases:', drawn, 'drawn,', traps, 'faction stops,', len(cases) - drawn - traps, 'not drawn')
