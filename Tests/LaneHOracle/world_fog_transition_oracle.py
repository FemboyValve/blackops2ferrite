"""Retail world / scripted fog transitions (Z-15): the per-view fog state the server's fog commands drive.

The unchanged t6mp client routines run in the isolated client-image harness (unicorn, nothing launched, no patch):
  R_InitModifierVolumes          t6mp 00728f10 (recovered t6zm 0088de70): the fog half of the refdef reset
  R_UpdateWorldFrameFog          t6mp 00728570 (recovered t6zm 0088d410): volume / modifier selection by
                                 refdef.worldFogMode (the 'r' server command's bank), the 1024-unit snap
  R_CheckWorldFogModifierVolumes t6mp 007284c0 (recovered t6zm 0088d360)
  R_UpdateFrameFog               t6mp 00726810 (recovered t6zm 0088b5d0): the smoothstep blend of worldFogNow /
                                 the scripted rg.clientFogs lerp, refdef.worldFogSnapTransition consumed
  R_SetFog (setter)              t6mp 0074b580, R_SwitchFog t6mp 0074b760: the CS_FOG owner (CG_ParseFog's callees)
(The recovered-source addresses are another build's; the t6mp ones were located by the refdef field offsets
worldFogSnapTransition 0x16dbc / worldFogUseSystemTime 0x16dbd / worldFogMode 0x16da2, shipped t6zm twins
00724420 / 00726180 / 007260d0 / 00726b20.)

Output: Data/world_fog_transition_client.json -- the inputs and, per rendered frame, the 20 dwords R_UpdateFrameFog
hands the backend (frontEndDataOut + 0x4741b4: the GfxFog R_SetFrameFog reads) plus the selected volume ids.
The suite world-fog-server replays the same inputs through T6ViewWorldFog / T6ClientFog and compares every bit.
usage: python -I world_fog_transition_oracle.py
"""
import json
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, '..', 'ViewOracle'))
from t6mp_image import T6mpImage

bits = lambda value: struct.unpack('<I', struct.pack('<f', value))[0]
fbits = lambda b: struct.unpack('<f', struct.pack('<I', b))[0]

RGP_WORLD = 0x35cf280          # rgp.world
FRONTEND = 0x343e400           # frontEndDataOut
FRONTEND_FOG = 0x4741b4        # GfxBackEndData fog (R_UpdateFrameFog's rep movsd target)
SCENE_TIME = 0x3574be8         # scene.def.time
CLIENT_FOGS = 0x360c374        # rg.clientFogs[0]

# GfxWorld fields R_UpdateWorldFrameFog / R_UpdateFrameFog / R_InitModifierVolumes read.
W_EXPOSURE_COUNT, W_INIT_EXPOSURE = 0x124, 0xb8
W_INIT_FOG_TRANSITION, W_INIT_FOG = 0xbc, 0xc0
W_VOLUME_COUNT, W_VOLUMES, W_VOLUME_PLANES = 0x134, 0x138, 0x140
W_MODIFIER_COUNT, W_MODIFIERS, W_MODIFIER_PLANES = 0x144, 0x148, 0x150
VOLUME_SIZE, MODIFIER_SIZE = 0x64, 0x30

# refdef_t
R_VIEWORG, R_TIME, R_TELEPORTED = 0x34, 0x6c, 0x16d84
R_BANK, R_NEW_VOLUME, R_SNAP, R_MODIFIER = 0x16da2, 0x16db0, 0x16dbc, 0x16e40

# GfxWorldFog: baseDist, halfDist, baseHeight, halfHeight, sunFogPitch, sunFogYaw, sunFogInner, sunFogOuter,
# fogColor rgb, fogOpacity, sunFogColor rgb, sunFogOpacity.
INIT_FOG = [200.0, 40000.0, 0.0, 0.0, 30.0, 45.0, 10.0, 60.0, 0.5, 0.25, 0.125, 0.75, 1.0, 0.5, 0.25, 0.5]
FOG_A = [20.0, 500.0, 64.0, 256.0, -15.0, 135.0, 5.0, 40.0, 0.0, 0.0, 1.0, 1.0, 0.25, 0.75, 1.0, 1.0]
FOG_B = [0.0, 179.7, -32.0, 0.5, 80.0, -60.0, 0.0, 90.0, 0.8, 0.6, 0.4, 0.9, 0.3, 0.3, 0.3, 0.2]
FOG_C = [90.0, 1200.0, 16.0, 2048.0, 5.0, 270.0, 20.0, 25.0, 0.1, 0.2, 0.3, 0.4, 0.9, 0.8, 0.7, 0.6]

# Volumes: (control = firstPlane << 16 | (planeCount - 1) << 8 | bank mask, fogTransitionTime, fog).
# Volume 0 (bank 1) and volume 1 (bank 2) both hold x <= 0; volume 2 (banks 4 and 8) holds x <= -500.
VOLUMES = [(0 << 16 | 0 << 8 | 0x01, 0.001, FOG_A), (1 << 16 | 0 << 8 | 0x02, 0.0025, FOG_B),
           (2 << 16 | 1 << 8 | 0x0c, 0.0005, FOG_C)]
VOLUME_PLANES = [(1.0, 0.0, 0.0, 0.0), (1.0, 0.0, 0.0, 0.0), (1.0, 0.0, 0.0, 500.0), (0.0, 0.0, 1.0, -4096.0)]
# Modifiers: (control, transitionTime, depthScale, heightScale, colorAdjust); modifier 0 (bank 1) holds y >= 100,
# modifier 1 (bank 2) y >= 300.
MODIFIERS = [(0 << 16 | 0 << 8 | 0x01, 0.002, 2.0, 0.5, (0.5, 0.75, 1.25, 0.8)),
             (1 << 16 | 0 << 8 | 0x02, 0.004, 0.25, 3.0, (1.5, 0.5, 0.25, 1.0))]
MODIFIER_PLANES = [(0.0, -1.0, 0.0, 100.0), (0.0, -1.0, 0.0, 300.0)]
INIT_TRANSITION = 0.00125

# Frames: (view, refdef.time, refdef.worldFogMode, playerTeleported, worldFogSnapTransition). The bank changes are
# what the server's "r <bank>" (setworldfogactivebank) or the CSC setworldfogactivebank write between two frames.
FRAMES = [
    ((100.0, 0.0, 0.0), 0, 1, 1, 0),        # spawn: teleport outside every volume -> initWorldFog snapped
    ((-10.0, 0.0, 0.0), 1000, 1, 0, 0),     # enter volume 0: blend starts (t = 0)
    ((-10.0, 0.0, 0.0), 1333, 1, 0, 0),
    ((-10.0, 0.0, 0.0), 1500, 1, 0, 0),
    ((-10.0, 0.0, 0.0), 1700, 2, 0, 0),     # 'r 2': volume 1 replaces volume 0 mid-blend
    ((-10.0, 0.0, 0.0), 1777, 2, 0, 0),
    ((-10.0, 0.0, 0.0), 1900, 2, 0, 0),
    ((-10.0, 0.0, 0.0), 2300, 2, 0, 0),     # past the transition: clamped to t = 1
    ((-10.0, 0.0, 0.0), 2350, 3, 0, 1),     # 'r 3' with worldFogSnapTransition: volume 0 snapped
    ((-10.0, 150.0, 0.0), 2400, 1, 0, 0),   # modifier 0 entered
    ((-10.0, 150.0, 0.0), 2650, 1, 0, 0),
    ((-10.0, 350.0, 0.0), 2700, 2, 0, 0),   # 'r 2': modifier 1 (bank 2) replaces modifier 0 mid-blend, volume 1
    ((-10.0, 350.0, 0.0), 2900, 2, 0, 0),
    ((-10.0, 50.0, 0.0), 3000, 2, 0, 0),    # leave the modifier: blend back to 1
    ((-10.0, 50.0, 0.0), 3100, 0, 0, 0),    # 'r 0': no bank -> initWorldFog blend
    ((-10.0, 50.0, 0.0), 3600, 0, 0, 0),
    ((-600.0, 50.0, 0.0), 3700, 4, 0, 0),   # 'r 4': volume 2 (two planes)
    ((-600.0, 50.0, 0.0), 4100, 4, 0, 0),
    ((-2000.0, 50.0, 0.0), 4200, 8, 0, 0),  # a move of more than 1024 units snaps
    ((-2000.0, 50.0, 5000.0), 4300, 8, 0, 0),  # above volume 2's top plane: initWorldFog after another > 1024 move
    ((-2000.0, 50.0, 5000.0), 4400, 1, 1, 0),  # a teleport snaps
    ((-10.0, 50.0, 0.0), 4500, 1, 0, 0),
    ((-10.0, 50.0, 0.0), 4250, 1, 0, 0),    # a clock behind the timestamp: negative t (no lower clamp)
]
INIT_ORIGIN = (100.0, 0.0, 0.0)

# Scripted fog (a world without fog volumes, R_UpdateFrameFog's client branch): CS_FOG strings at scene times, then
# frames. A string of one token is CG_ParseFog's switch to fog index 0 over that many milliseconds.
CLIENT_EVENTS = [
    ('fog', 1000, '10 0.125 0.25 12 0.25 0.5 0.75 250 2 0.125 0.25 0.5 1 0 0 15 45 0.9'),
    ('frame', 1000), ('frame', 1100), ('frame', 1250), ('frame', 1400),
    ('fog', 1500, '40 0.25 0.5 24 0.75 0.25 0.5 600 1 0.5 0.25 0.125 0 1 0 30 60 0.5'),
    ('frame', 1500), ('frame', 1650), ('frame', 1777),
    ('fog', 1800, '5 0.0625 0 -8 1 1 1 0 1.5 1 0.5 0 0.6 0.8 0 0 90 1'),  # zero transition: instant
    ('frame', 1800), ('frame', 1900),
    ('fog', 2000, '300'),                                                # index 0 over 300 ms
    ('frame', 2000), ('frame', 2150), ('frame', 2400),
]


def parse_fog(text):
    """CG_ParseFog's 17 setter arguments and the transition (or the one-token index-0 switch)."""
    tokens = text.split()
    if len(tokens) == 1:
        return None, int(float(tokens[0]))
    v = [float(x) for x in tokens]
    # string: start density height baseline r g b duration scale sunr sung sunb dirx diry dirz sunStart sunEnd opacity
    # setter: start r g b density height baseline scale sunr sung sunb dirx diry dirz sunStart sunEnd opacity
    setter = [v[0], v[4], v[5], v[6], v[1], v[2], v[3], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15], v[16],
              v[17]]
    return setter, int(tokens[7])


def build_world(t, with_volumes):
    world = t.alloc(0x400)
    t.w32(RGP_WORLD, world)
    t.w32(world + W_EXPOSURE_COUNT, 0)
    t.wf(world + W_INIT_EXPOSURE, 1.0)
    t.wf(world + W_INIT_FOG_TRANSITION, INIT_TRANSITION)
    t.wf(world + W_INIT_FOG, *INIT_FOG)
    if not with_volumes:
        return world
    volumes = t.alloc(VOLUME_SIZE * len(VOLUMES))
    for i, (control, transition, fog) in enumerate(VOLUMES):
        p = volumes + i * VOLUME_SIZE
        t.w32(p + 0xc, control)
        t.wf(p + 0x1c, transition)
        t.wf(p + 0x24, *fog)
    planes = t.alloc(16 * len(VOLUME_PLANES))
    for i, plane in enumerate(VOLUME_PLANES):
        t.wf(planes + 16 * i, *plane)
    modifiers = t.alloc(MODIFIER_SIZE * len(MODIFIERS))
    for i, (control, transition, depth, height, color) in enumerate(MODIFIERS):
        p = modifiers + i * MODIFIER_SIZE
        t.w32(p, control)
        t.wf(p + 0x14, transition, depth, height, *color)
    modifier_planes = t.alloc(16 * len(MODIFIER_PLANES))
    for i, plane in enumerate(MODIFIER_PLANES):
        t.wf(modifier_planes + 16 * i, *plane)
    t.w32(world + W_VOLUME_COUNT, len(VOLUMES))
    t.w32(world + W_VOLUMES, volumes)
    t.w32(world + W_VOLUME_PLANES, planes)
    t.w32(world + W_MODIFIER_COUNT, len(MODIFIERS))
    t.w32(world + W_MODIFIERS, modifiers)
    t.w32(world + W_MODIFIER_PLANES, modifier_planes)
    return world


def setup(t, with_volumes):
    t.reset_heap()
    backend = t.alloc(0x474300)
    t.w32(FRONTEND, backend)
    t.write(CLIENT_FOGS, bytes(0x1e4 * 4))
    build_world(t, with_volumes)
    refdef = t.alloc(0x17100)
    t.wf(refdef + R_VIEWORG, *INIT_ORIGIN)
    t.call(0x728f10, [refdef])  # R_InitModifierVolumes
    assert struct.unpack('<H', t.read(refdef + R_BANK, 2))[0] == 1
    return backend, refdef


def render(t, backend, refdef, view, time, bank, teleported, snap, scene_time=None):
    t.wf(refdef + R_VIEWORG, *view)
    t.w32(refdef + R_TIME, time)
    t.write(refdef + R_BANK, struct.pack('<H', bank))
    t.w32(refdef + R_TELEPORTED, teleported)
    t.write(refdef + R_SNAP, bytes([snap]))
    t.w32(SCENE_TIME, time if scene_time is None else scene_time)
    t.call(0x728570, [refdef])  # R_UpdateWorldFrameFog
    t.call(0x726810, [refdef])  # R_UpdateFrameFog
    assert t.read(refdef + R_SNAP, 1) == b'\0', 'R_UpdateFrameFog consumes worldFogSnapTransition'
    volume, modifier = struct.unpack('<h', t.read(refdef + R_NEW_VOLUME, 2))[0], \
        struct.unpack('<h', t.read(refdef + R_MODIFIER, 2))[0]
    return t.rbits(backend + FRONTEND_FOG, 20), volume, modifier


def main():
    t = T6mpImage()
    backend, refdef = setup(t, True)
    world_frames = []
    for view, time, bank, teleported, snap in FRAMES:
        fog, volume, modifier = render(t, backend, refdef, view, time, bank, teleported, snap)
        world_frames.append({'view': [bits(x) for x in view], 'time': time, 'bank': bank, 'teleported': teleported,
                             'snap': snap, 'volume': volume, 'modifier': modifier, 'fog': fog})
        print('world t=%5d bank=%d tp=%d snap=%d volume=%2d modifier=%2d fog=%s' % (
            time, bank, teleported, snap, volume, modifier, ' '.join('%08x' % b for b in fog)))

    backend, refdef = setup(t, False)
    client = []
    for event in CLIENT_EVENTS:
        if event[0] == 'fog':
            _, now, text = event
            setter, duration = parse_fog(text)
            if setter is None:
                t.call(0x74b760, [0, 0, now, duration])
            else:
                t.call(0x74b580, [0] + [bits(v) for v in setter])
                t.call(0x74b760, [0, 1, now, duration])
            client.append({'fog': text, 'time': now})
        else:
            now = event[1]
            # The refdef clock differs from scene.def.time on purpose: the client branch reads the scene's.
            fog, _, _ = render(t, backend, refdef, INIT_ORIGIN, now + 7, 1, 0, 0, scene_time=now)
            client.append({'frame': now, 'fog': fog})
            print('client t=%5d fog=%s' % (now, ' '.join('%08x' % b for b in fog)))

    data = {
        'source': 't6mp 00728f10 / 00728570 / 007284c0 / 00726810 / 0074b580 / 0074b760 (world_fog_transition_oracle.py)',
        'initFog': [bits(x) for x in INIT_FOG], 'initTransition': bits(INIT_TRANSITION),
        'initOrigin': [bits(x) for x in INIT_ORIGIN],
        'volumes': [{'control': c, 'transition': bits(tt), 'fog': [bits(x) for x in f]} for c, tt, f in VOLUMES],
        'volumePlanes': [[bits(x) for x in p] for p in VOLUME_PLANES],
        'modifiers': [{'control': c, 'transition': bits(tt), 'depth': bits(d), 'height': bits(h),
                       'color': [bits(x) for x in col]} for c, tt, d, h, col in MODIFIERS],
        'modifierPlanes': [[bits(x) for x in p] for p in MODIFIER_PLANES],
        'frames': world_frames,
        'client': client,
    }
    out = os.path.join(HERE, 'Data', 'world_fog_transition_client.json')
    with open(out, 'w', newline='\n') as f:
        json.dump(data, f, indent=1)
    print('wrote %s (%d world frames, %d client events)' % (out, len(world_frames), len(client)))


main()
