"""Retail differential for the client's film pass constants (Source/BlackOps2CSharp/Client/T6ClientFilmPass.cs).

The unchanged t6mp.exe routines run in unicorn:

  RB_SetVisionSetColorCorrection  0x00766cf0  (viewInfo on the stack; writes the code constants 0x6b .. 0x78 and, with
                                               useColorControl off, the identity colour matrix 0x22 .. 0x24)
  R_SetFilmInfo                   0x0072aaf0  (viewInfo, sceneParms, refdef; its R_TestLutVolumes is 0x0072aa30)

No hooks and no patches. What is not the client's:
  * the view (viewInfo, its postFxInfo at +0x77c), the scene parms (film at +0x90) and the refdef are harness memory
    laid out as the routines read them: refdef.frametime +0x68, playerTeleported +0x16d84, lutBankMask +0x16e88,
    lutScriptIndex +0x16e8a, newLutVolumeId +0x16e8c, oldLutVolumeId +0x16e8e, lutBlendWeights +0x16e94;
  * rgp.world (0x035cf280) is a harness GfxWorld holding only the LUT volumes (lutVolumeCount +0x154, lutVolumes +0x158,
    lutVolumePlanes +0x160; GfxLutVolume is 0x24 bytes: control +0xc, lutTransitionTime +0x1c, lutIndex +0x20);
  * r_filmUseTweaks (0x034556b8) is not registered (a null dvar reads false), so the film is the scene parms' copy.
The constants are read back from the source state (gfxCmdBufSourceState.input.consts at 0x03a58300 + id * 16). Floats
are compared as bit patterns.
"""
import hashlib
import json
import os
import random
import struct

from t6mp_image import T6mpImage, T6MP

CONSTS = 0x3a58300
RGP_WORLD = 0x35cf280
R_FILM_USE_TWEAKS = 0x34556b8


def bits(value):
    return struct.unpack('<I', struct.pack('<f', value))[0]


def f32(value):
    return struct.unpack('<f', struct.pack('<f', value))[0]


def run():
    image = T6mpImage()
    rng = random.Random(0x766cf0)
    out = {'imageSha256': hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(), 'hooks': [], 'patches': []}
    view = image.alloc(0x1000)
    post = image.alloc(0x1000)
    scene = image.alloc(0x400)
    image.w32(view + 0x77c, post)
    image.w32(R_FILM_USE_TWEAKS, 0)

    # ---- RB_SetVisionSetColorCorrection ----
    def film(kind):
        """56 floats in the refdef order: range S, range E, shadow R/G/B, midtone R/G/B, hilight R/G/B, gamma,
        saturation, blend."""
        values = [f32(rng.uniform(-2, 2)) for _ in range(56)]
        if kind == 0:      # an ordered range, as a vision file writes it
            s = sorted(f32(rng.uniform(0, 1)) for _ in range(8))
            values[0:4] = [s[0], s[2], s[4], s[6]]
            values[4:8] = [s[1], s[3], s[5], s[7]]
        elif kind == 1:    # every epsilon branch: start == end
            v = f32(rng.uniform(0, 1))
            values[0:8] = [v] * 8
        elif kind == 2:    # multiples of 1/16 (exact ties between the compared pairs)
            values[0:8] = [rng.randrange(0, 17) / 16.0 for _ in range(8)]
        elif kind == 3:    # the identity film of a default vision
            values = [0, 0, 1, 1, 0, 0, 1, 1] + [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0] * 3 + [1, 1, 1, 0] + [0.2126, 0.7152, 0.0722, 1] + [1, 1, 1, 0]
            values = [f32(v) for v in values]
        return values

    rows = []
    for index in range(600):
        values = film(index % 5 if index else 3)
        image.wf(post + 0x28, *values)
        image.write(post + 0xdf8, b'\0')        # useColorControl
        image.call(0x766cf0, (view,))
        rows.append([[bits(v) for v in values], image.rbits(CONSTS + 0x6b * 16, 14 * 4), image.rbits(CONSTS + 0x22 * 16, 12)])
    out['colorCorrection'] = rows

    # ---- R_SetFilmInfo: the LUT volume machine ----
    def world_of(seed):
        """Axis boxes as six planes each (a point is inside when no plane's dot is above 0)."""
        local = random.Random(seed)
        count = seed % 5            # 0 volumes for the first world
        volumes, planes = [], []
        for _ in range(count):
            lo = [local.randrange(-8, 4) * 64.0 for _ in range(3)]
            hi = [lo[axis] + local.randrange(1, 8) * 64.0 for axis in range(3)]
            first = len(planes)
            for axis in range(3):
                normal = [0.0, 0.0, 0.0]
                normal[axis] = 1.0
                planes.append(normal + [-hi[axis]])
                normal = [0.0, 0.0, 0.0]
                normal[axis] = -1.0
                planes.append(normal + [lo[axis]])
            control = (first << 16) | (5 << 8) | local.choice([1, 2, 4, 3, 7])
            transition = local.choice([0.0, 0.5, 1.0, 2.0, 0.125])
            index = local.choice([-1, 0, 1, 2, 3, 5, 31, 33])
            volumes.append([control, bits(transition), index])
        return volumes, planes

    def install(volumes, planes):
        world = image.alloc(0x400)
        if volumes:
            base = image.alloc(len(volumes) * 0x24)
            for i, (control, transition, index) in enumerate(volumes):
                image.w32(base + i * 0x24 + 0xc, control)
                image.w32(base + i * 0x24 + 0x1c, transition)
                image.w32(base + i * 0x24 + 0x20, index)
            plane_base = image.alloc(len(planes) * 16)
            for i, plane in enumerate(planes):
                image.wf(plane_base + i * 16, *plane)
            image.w32(world + 0x158, base)
            image.w32(world + 0x160, plane_base)
        image.w32(world + 0x154, len(volumes))
        image.w32(world + 0x15c, len(planes))
        image.w32(RGP_WORLD, world)

    runs = []
    for seed in range(40):
        image.reset_heap()
        view = image.alloc(0x1000)
        post = image.alloc(0x1000)
        scene = image.alloc(0x400)
        refdef = image.alloc(0x17000)
        image.w32(view + 0x77c, post)
        volumes, planes = world_of(seed)
        install(volumes, planes)
        # R_InitModifierVolumes (server 0088de70): bank mask 1, script index -1, weight 0 at 1, both volume ids -1.
        image.write(refdef + 0x16e88, struct.pack('<HhhH', 1, -1, -1, 0xffff))
        image.wf(refdef + 0x16e94, 1.0)
        local = random.Random(0x72aaf0 + seed)
        scene_film = [bits(f32(local.uniform(-4, 4))) for _ in range(0x44)]
        image.write(scene + 0x90, struct.pack('<%dI' % 0x44, *scene_film))
        frames = []
        origin = [0.0, 0.0, 0.0]
        for frame in range(120):
            if frame % 7 == 0:
                origin = [local.randrange(-10, 10) * 48.0 + 8.0 for _ in range(3)]
            frametime = local.choice([0, 1, 8, 16, 33, 50, 250, 1000])
            teleported = 1 if local.random() < 0.06 else 0
            if local.random() < 0.08:
                image.write(refdef + 0x16e88, struct.pack('<H', local.choice([1, 2, 4, 3, 7, 0])))
            if local.random() < 0.05:
                image.write(refdef + 0x16e8a, struct.pack('<h', local.choice([-1, 0, 1, 3])))
            mask, script = struct.unpack('<Hh', image.read(refdef + 0x16e88, 4))
            image.wf(view + 0x100, *origin)
            image.w32(refdef + 0x68, frametime)
            image.w32(refdef + 0x16d84, teleported)
            image.call(0x72aaf0, (view, scene, refdef))
            new, old = struct.unpack('<hh', image.read(refdef + 0x16e8c, 4))
            lut_a, lut_b = struct.unpack('<HH', image.read(post + 0x108, 4))
            assert image.rbits(post + 0x24, 0x44)[:0x39] == scene_film[:0x39]
            frames.append([[bits(v) for v in origin], frametime, teleported, mask, script, new, old,
                           image.rbits(refdef + 0x16e94, 32), lut_a, lut_b, image.rbits(post + 0x110, 2),
                           struct.unpack('<h', image.read(view + 0xc3e, 2))[0]])
        runs.append({'volumes': volumes, 'planes': [[bits(v) for v in plane] for plane in planes], 'frames': frames})
    out['lut'] = runs

    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_film_pass.json')
    with open(target, 'w') as handle:
        json.dump(out, handle, separators=(',', ':'))
    print('%d colour-correction and %d LUT volume frames in %d worlds written; no hooks or patches'
          % (len(rows), sum(len(r['frames']) for r in runs), len(runs)))


if __name__ == '__main__':
    run()
