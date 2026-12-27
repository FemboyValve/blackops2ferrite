"""LUI entity container oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python entity_container_oracle.py [out.g.cs] [case-count]
Writes Source/BlackOps2CSharp/Client/T6EntityContainerOracle.g.cs, replayed by the HUD suite `entity-container-oracle`
(`BlackOps2CSharpTests hud <install> mp_raid entity-container-oracle`).

Runs t6mp's 0098d210 (the placement of one animation state of an entity container, the body of LUIElement_EntityContainer
Layout 0098d5f0) or 0098d0d0 (its stop-updating alpha refresh) whole on random cgame / cgs / placement / dvar / element
states. The image's own code runs for WorldPosToLUIPos 0058ad80, the edge clamp 0098cc00, the target fade 0098cfe0, the
fade clock 0098cb90 / 0098cb20, CG_GetPredictedPlayerState 005b5f30, the placement 004c7ef0 and Dvar_GetInt 00441060 /
Dvar_GetBool 00478710 / Dvar_GetFloat 005be6f0 (over fake dvars at the image's dvar pointers). Replaced, with what the
port's replay sets up the same way:
  * 006678c0 the UI context of the local client: 0 (PC has the one context; the port's ScrPlace_GetView(0));
  * 005178d0 LUI_BeginEventWithElement: records the event name and returns false (the replay passes L = 0, for which the
    port's LUI_BeginEventWithElement returns false); the row keeps the events, the replay checks them against bit 5;
  * 004ecfd0 Com_Error: a stop (dedicated is 0 in every case, so it is never reached).
cg_entitiesArray[0] (01140878) points at the case's centities (pose.origin +0x2c; the replay's CgameEntityPose).
"""
import math, os, random, struct, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from t6mp_image import T6mpImage, SENTINEL
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Client',
                                                         'T6EntityContainerOracle.g.cs')
CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 800

PLACE = 0x0098d210
HOLD = 0x0098d0d0
image = T6mpImage()
u = image.uc
CG = image.alloc(0x90000)
CGS = image.alloc(0x100)
ENTITIES = image.alloc(0x3ff * 0x380)
ELEMENT = image.alloc(0x200)
STATE = image.alloc(0x100)
SCRPLACE = 0x12c2300
image.w32(0x113f18c, CG)
image.w32(0x113f168, CGS)
image.w32(0x1140878, ENTITIES)

# the dvars the routines read, at the image's pointers (names checked against their registrations: 004f3c22..004f3fe7,
# 00719d71, and dedicated 02562bc0)
DVARS = [  # (pointer, kind, name)
    (0x3455aec, 1, 'r_dualPlayActive'),
    (0x10a3424, 2, 'waypointOffscreenPointerHeight'),
    (0x10a38fc, 2, 'waypointOffscreenPointerDistance'),
    (0x10a38f8, 2, 'waypointOffscreenPadLeft'),
    (0x10a38d8, 2, 'waypointOffscreenPadRight'),
    (0x10a3428, 2, 'waypointOffscreenPadTop'),
    (0x10a38c0, 2, 'waypointOffscreenPadBottom'),
    (0x10a38b4, 1, 'waypointOffscreenRoundedCorners'),
    (0x10a38dc, 2, 'waypointOffscreenCornerRadius'),
    (0x10a38bc, 6, 'waypointTimeFade'),
    (0x10a38e8, 2, 'waypointDistFade'),
    (0x2562bc0, 6, 'dedicated'),
]
DV = {}
for pointer, kind, name in DVARS:
    d = image.alloc(0x60)
    image.w32(d + 0x10, kind)
    image.w32(pointer, d)
    DV[name] = d

state = {}


def ret(uc, value=None):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if value is not None:
        uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)


def arg(uc, n):
    return image.r32(uc.reg_read(UC_X86_REG_ESP) + 4 + 4 * n)


def cstring(address):
    out = bytearray()
    while True:
        c = image.read(address + len(out), 1)[0]
        if c == 0:
            return out.decode('latin1')
        out.append(c)


def hook(uc, address, size, data):
    if address == 0x6678c0:
        ret(uc, 0)
    elif address == 0x5178d0:
        assert arg(uc, 0) == ELEMENT and arg(uc, 2) == 0
        state['events'].append(cstring(arg(uc, 1)))
        ret(uc, 0)
    elif address == 0x4ecfd0:
        raise RuntimeError('Com_Error reached')


for a in (0x6678c0, 0x5178d0, 0x4ecfd0):
    u.hook_add(UC_HOOK_CODE, hook, begin=a, end=a)

r = random.Random(20261011)


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def rf(lo, hi):
    return f32(r.uniform(lo, hi))


def pick(*choices):
    return r.choice(choices)


def angles_to_axis(pitch, yaw):
    """A float view axis (forward, left, up) of pitch / yaw; any orthonormal-ish float rows will do for the oracle."""
    p, y = math.radians(pitch), math.radians(yaw)
    fwd = [math.cos(p) * math.cos(y), math.cos(p) * math.sin(y), -math.sin(p)]
    left = [-math.sin(y), math.cos(y), 0.0]
    up = [math.sin(p) * math.cos(y), math.sin(p) * math.sin(y), math.cos(p)]
    return [f32(v) for v in fwd + left + up]


EVENTS = {'entity_container_clamped': 1, 'entity_container_unclamped': 2}
cases = []
for n in range(CASES):
    hold = 1 if n % 4 == 3 else 0
    state_is_element = 1 if (hold or r.random() < 0.3) else 0
    options = r.randrange(0, 64)
    if r.random() < 0.6:
        options |= 4                                   # exercise the edge clamp most of the time
    ent_num = pick(-1, -1, r.randrange(0, 0x3ff), r.randrange(0, 0x3ff))
    view = [rf(-3000, 3000), rf(-3000, 3000), rf(-100, 400)]
    pitch, yaw = rf(-80, 80), rf(-180, 180)
    axis = angles_to_axis(pitch, yaw)
    fov = rf(30, 110)
    tan_x = f32(math.tan(math.radians(fov) * 0.5))
    tan_y = f32(tan_x * pick(0.5625, 0.75, rf(0.4, 1.0)))
    ent_origin = [rf(-6000, 6000), rf(-6000, 6000), rf(-200, 600)]
    mode = r.random()
    if mode < 0.08:
        world = [f32(view[i] - axis[i] * rf(1, 50)) for i in range(3)]   # straight behind: the 1440 arm
        offset = [f32(w - (ent_origin[i] if ent_num >= 0 else 0.0)) for i, w in enumerate(world)]
    elif mode < 0.14:
        k = rf(1, 60)
        world = [f32(view[i] - axis[i] * k + axis[3 + i] * rf(-0.0005, 0.0005)) for i in range(3)]
        offset = [f32(w - (ent_origin[i] if ent_num >= 0 else 0.0)) for i, w in enumerate(world)]
    elif mode < 0.5:
        d, sx, sy = rf(50, 3000), r.uniform(-0.6, 0.6), r.uniform(-0.4, 0.4)
        world = [f32(view[i] + axis[i] * d + axis[3 + i] * d * sx + axis[6 + i] * d * sy) for i in range(3)]   # in view
        offset = [f32(w - (ent_origin[i] if ent_num >= 0 else 0.0)) for i, w in enumerate(world)]
    else:
        offset = [rf(-200, 200), rf(-200, 200), rf(-50, 120)] if ent_num >= 0 else \
                 [f32(view[0] + r.uniform(-4000, 4000)), f32(view[1] + r.uniform(-4000, 4000)), rf(-100, 500)]
    rect = [rf(-60, 0), rf(-60, 0), rf(0, 60), rf(0, 60)]
    element_rect = rect if state_is_element else [rf(-60, 0), rf(-60, 0), rf(0, 60), rf(0, 60)]
    element_flags = r.getrandbits(32)
    ads = pick(0.0, 1.0, 1.0, rf(0, 1), f32(0.5))
    time = r.randrange(1000, 200000)
    fade_time = pick(0, time - r.randrange(0, 1500), time + r.randrange(0, 1500))
    aspect = pick(f32(16 / 9), f32(4 / 3), rf(1.0, 2.4))
    vw = pick(1280.0, 1920.0, rf(640, 2560))
    vh = pick(720.0, 1080.0, rf(480, 1440))
    tmin = [rf(0, 60), rf(0, 60)]
    tmax = [f32(vw - r.uniform(0, 60)), f32(vh - r.uniform(0, 60))]
    s2r = [f32(vw / 640.0), f32(vh / 480.0)]
    dual = 1 if r.random() < 0.1 else 0
    pointer_h, pointer_d = pick(f32(12.0), rf(1, 40)), pick(f32(30.0), rf(1, 60))
    pads = [pick(f32(103.0), rf(0, 150)), pick(f32(52.0), rf(0, 150)), pick(f32(4.0), rf(0, 80)), pick(f32(30.0), rf(0, 80))]
    rounded = 1 if r.random() < 0.7 else 0
    radius = pick(f32(105.0), rf(0, 200))
    time_fade = pick(500, 0, r.randrange(1, 2000))
    dist_fade = pick(f32(300.0), f32(0.0), rf(1, 900))

    image.write(CG, bytes(0x90000))
    image.write(CGS, bytes(0x100))
    image.write(ELEMENT, bytes(0x200))
    image.write(STATE, bytes(0x100))
    image.wf(CG + 0x4d8b0, tan_x, tan_y)
    image.wf(CG + 0x4d8c0, fov)
    image.wf(CG + 0x4d8c4, *view)
    image.wf(CG + 0x4d8d4, *axis)
    image.w32(CG + 0x4808c, time)
    image.w32(CG + 0x69884, fade_time)
    image.wf(CG + 0x480a8 + 0x1e0, ads)
    image.wf(CGS + 0x10, aspect)
    image.write(SCRPLACE, bytes(0x7c))
    image.wf(SCRPLACE + 0x0, *s2r)
    image.wf(SCRPLACE + 0x40, vw, vh)
    image.wf(SCRPLACE + 0x60, *tmin)
    image.wf(SCRPLACE + 0x68, *tmax)
    cent = ENTITIES + (ent_num if ent_num >= 0 else 0) * 0x380
    image.write(cent, bytes(0x380))
    image.wf(cent + 0x2c, *ent_origin)
    image.w32(DV['r_dualPlayActive'] + 0x18, dual)
    image.wf(DV['waypointOffscreenPointerHeight'] + 0x18, pointer_h)
    image.wf(DV['waypointOffscreenPointerDistance'] + 0x18, pointer_d)
    for name, value in zip(('PadLeft', 'PadRight', 'PadTop', 'PadBottom'), pads):
        image.wf(DV['waypointOffscreen' + name] + 0x18, value)
    image.w32(DV['waypointOffscreenRoundedCorners'] + 0x18, rounded)
    image.wf(DV['waypointOffscreenCornerRadius'] + 0x18, radius)
    image.w32(DV['waypointTimeFade'] + 0x18, time_fade)
    image.wf(DV['waypointDistFade'] + 0x18, dist_fade)
    image.w32(DV['dedicated'] + 0x18, 0)
    image.w32(ELEMENT + 0xc, element_flags)
    image.wf(ELEMENT + 0x14, *element_rect)
    image.write(ELEMENT + 0xb8, struct.pack('<hH', ent_num, options))
    image.wf(ELEMENT + 0x120, *offset)
    target = ELEMENT if state_is_element else STATE
    image.wf(target + 0x14, *rect)
    image.wf(target + 0x54, rf(0, 1))
    state['events'] = []
    if hold:
        image.call(HOLD, [0, target], regs={'esi': ELEMENT})
    else:
        image.call(PLACE, [0, target, 0], regs={'edi': ELEMENT})
    out_global = image.rbits(target + 0x24, 4)
    out_alpha = image.rbits(target + 0x54)[0]
    out_flags = image.r32(ELEMENT + 0xc)
    out_options = struct.unpack('<H', image.read(ELEMENT + 0xba, 2))[0]
    out_fade_time = image.r32(CG + 0x69884)
    events = [EVENTS[e] for e in state['events']]
    assert len(events) <= 1
    if events:
        assert ((options ^ out_options) & 0x20) != 0 and events[0] == (1 if out_options & 0x20 else 2)
    else:
        assert ((options ^ out_options) & 0x20) == 0

    row = [hold, state_is_element, options, ent_num & 0xffff]
    row += [bits(x) for x in view + axis + [tan_x, tan_y, fov] + ent_origin + offset + rect + element_rect]
    row += [element_flags, bits(ads), time, fade_time & 0xffffffff, bits(aspect)]
    row += [bits(x) for x in [vw, vh] + tmin + tmax + s2r]
    row += [dual, bits(pointer_h), bits(pointer_d)] + [bits(x) for x in pads]
    row += [rounded, bits(radius), time_fade, bits(dist_fade)]
    row += out_global + [out_alpha, out_flags, out_options, out_fade_time, events[0] if events else 0]
    cases.append(row)

ROW = len(cases[0])
with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/ViewOracle/entity_container_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal static partial class T6EntityContainerTests\n{\n')
    f.write('    const int OracleRow = %d;\n\n' % ROW)
    f.write('    static readonly uint[] Oracle =\n    [\n')
    for row in cases:
        f.write('        ' + ' '.join('0x%x,' % (v & 0xffffffff) for v in row) + '\n')
    f.write('    ];\n}\n')
clamped = sum(1 for c in cases if c[-1] == 1)
unclamped = sum(1 for c in cases if c[-1] == 2)
print('wrote', OUT, len(cases), 'cases (row', ROW, '):', clamped, 'clamped events,', unclamped, 'unclamped events,',
      sum(1 for c in cases if c[0]), 'hold cases')
