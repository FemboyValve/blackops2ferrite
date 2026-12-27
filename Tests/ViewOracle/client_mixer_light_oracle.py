"""Retail differential for the mixer light behaviours (Source/BlackOps2CSharp/Client/T6ClientScriptMixerLights.cs).

Usage: python client_mixer_light_oracle.py [out.g.cs] [sequences-per-behaviour]
Writes Source/BlackOps2CSharp/Client/T6ClientMixerLightOracle.g.cs (replayed by the `client-mixer-lights` HudSuite).

The unchanged t6mp.exe routines run in unicorn (t6zm twins instruction-identical, build/t6-G-B6c-20261011/twin.log):
  cg_hardcodedLightBehaviors (t6mp 0x00d46134, 12 function pointers; index 7 light_solid is NULL):
    0 firecaster 0x00498a00, 1 fire_flicker 0x00598560 (-> 0x005bc8c0), 2 electrical_flicker 0x0050aba0,
    3 flicker_then_stop 0x0052bb50, 4 generic_double_strobe 0x00512580, 5 generic_strobe 0x00587bd0,
    6 light_off 0x00570c20, 8 television 0x004d7050, 9 generic_flickering 0x004f6350, 10 generic_pulsing 0x005d8fd0,
    11 explode_then_flicker 0x00419180; each (mixer, lightParams, cg, dominant).
  robot_mixer_behavior 0x0055a510 (mixer, cg), cg_hardcodedMixerBehaviors[0] (0x00d46100).
  CG_HandleSpinnerLights 0x0054fbf0 (cg, mixer, time).
They reach, unstubbed: CG_SetMixerLightIntensity 0x00706360 (with its exploder / light-model threshold switch),
flrand 0x006d2690 / irand 0x0056b250 over the client random seed 0x00d631f8, _ftol2 0x00a74ee0, Byte4PackRgba
0x00589270, the 0x0065c010 lerp, CScriptMover_Rotate 0x007c4ca0 -> CScriptMover_SetupMove 0x007c4260 ->
BG_EvaluateTrajectory 0x0047f7a0, AngleVectors 0x0056bdc0 and SpotLightViewMatrix 0x00472920.
Hooked (the harness's): CG_PlaySound 0x0040a990 (counted; no row carries a sound alias), the mover's allocator
0x0059f9a0 (a zeroed 0x60 block), CG_DeleteLightModels 0x005083f0 and CG_CreateLightModelsAndFX 0x006854e0 (recorded;
the created model entity is a fresh centity posed like the parent, as the retail routine poses it).
CScriptMover_SetupMove starts the new trajectory at cg.bgs.time (cg +0x699d8), which retail's CG_DrawActiveFrame sets to
the previous frame's cg.time (t6mp 0055ca9d, with cg.oldTime). Each rotate row runs with bgs.time = cg.time - frametime
(frametime 0, a frame of 1..100 ms, or up to a second; drawn from its own generator so the other rows keep their
values), and the port replays it through its client frame clock (T6ClientScriptMovers.cs BgsTime, F-CLMOVER), so the
rows verify the whole CG_HandleSpinnerLights -> CScriptMover_Rotate -> SetupMove chain including its start time.
The mixer's exploder id is 0 (no exploder callback); its light-model parent is a centity whose model index is compared.
Floats are compared as bit patterns.
"""
import os
import random
import struct
import sys

from t6mp_image import T6mpImage
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX
from unicorn import UC_HOOK_CODE

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Client',
                                                         'T6ClientMixerLightOracle.g.cs')
SEQUENCES = int(sys.argv[2]) if len(sys.argv) > 2 else 10

BEHAVIOURS = 0x00d46134
ROBOT, SPINNER = 0x0055a510, 0x0054fbf0
FIRE_FLICKER = 0x00598560
CG_ARRAY, SEED = 0x0113f18c, 0x00d631f8
CG_TIME, CG_BGS_TIME, CG_PRIMARY_LIGHTS, GFX_LIGHT = 0x4808c, 0x699d8, 0x4e750, 0x160
PLAY_SOUND, MOVER_ALLOC, DELETE_MODELS, CREATE_MODELS = 0x0040a990, 0x0059f9a0, 0x005083f0, 0x006854e0
SL_BUFFER = 0x02c22aa4
UNSET = 0xff7fffff
SENTINEL = 0x7fa5a5a5
LIGHTS = 8
# centity_t: pose.origin +0x2c, pose.angles +0x38, nextState +0x1dc (index +0x2b8, lerp.pos +0x1e8, lerp.apos +0x20c,
# lerp.u +0x230), cScriptMover +0x308.
POSE_ANGLES, INDEX, APOS, LIGHT_U, SCRIPT_MOVER = 0x38, 0x2b8, 0x20c, 0x230, 0x308
# _mixerLight_t: pLight +0, lightChannel[2] +4 (0x90 each), bActive +0x12c, startCrossfadeTime +0x130,
# pMixerLogic +0x13c, rotateTime +0x140, nextRotateEndTime +0x144, p[4] +0x148, state +0x158,
# spinnerModels +0x15c (state, on, off, tagName +8, fxDef +0xc, pParentEnt +0x10, modelEntity +0x14, fxId +0x18),
# lightModels +0x178 (on +0x17a, off +0x17c, pParentEnt +0x188), exploderID +0x194.
CHANNEL = 4

image = T6mpImage()
uc = image.uc
r = random.Random(0x47b2a0)
cg = image.alloc(CG_PRIMARY_LIGHTS + LIGHTS * GFX_LIGHT + 0x100)
image.w32(CG_ARRAY, cg)
image.w32(SL_BUFFER, image.alloc(0x100))
image.w32(0x043c7bc8, 1)   # __sse2_available: _ftol2 (0x00a74ee0) takes its cvttsd2si path, as at run time
table = [image.r32(BEHAVIOURS + 4 * k) for k in range(12)]
index_of = {fn: k for k, fn in enumerate(table) if fn}
index_of[0] = -1

sound_calls = []
deleted = []
created = []
fresh = []


def hook_return(value=None):
    def handler(u, address, size, data):
        sp = u.reg_read(UC_X86_REG_ESP)
        ret = struct.unpack('<I', u.mem_read(sp, 4))[0]
        data(u, sp)
        if value is not None:
            u.reg_write(UC_X86_REG_EAX, value() if callable(value) else value)
        u.reg_write(UC_X86_REG_ESP, sp + 4)
        u.reg_write(UC_X86_REG_EIP, ret)
    return handler


def arg(u, sp, k):
    return struct.unpack('<I', u.mem_read(sp + 4 + 4 * k, 4))[0]


def on_sound(u, sp):
    sound_calls.append(arg(u, sp, 5))


def on_alloc(u, sp):
    pass


def on_delete(u, sp):
    model = arg(u, sp, 0)
    deleted.append(model)
    image.w32(model + 0x14, 0)
    image.w32(model + 0x18, 0)


def on_create(u, sp):
    model, index, fx, tag = arg(u, sp, 1), arg(u, sp, 2) & 0xffff, arg(u, sp, 3), arg(u, sp, 4)
    created.append((index, fx, tag))
    if index == 0:
        return
    parent = image.r32(model + 0x10)
    cent = image.alloc(0x400)
    image.write(cent + 0x2c, image.read(parent + 0x2c, 24))
    image.write(cent + INDEX, struct.pack('<h', index))
    image.w32(model + 0x14, cent)
    fresh.append(cent)


def add_hook(address, handler, data):
    uc.hook_add(UC_HOOK_CODE, lambda u, a, s, d: handler(u, a, s, data), begin=address, end=address)


add_hook(PLAY_SOUND, hook_return(), on_sound)
add_hook(MOVER_ALLOC, hook_return(lambda: image.alloc(0x60)), on_alloc)
add_hook(DELETE_MODELS, hook_return(), on_delete)
add_hook(CREATE_MODELS, hook_return(), on_create)


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', f32(x)))[0]


def rf(lo, hi):
    return f32(r.uniform(lo, hi))


def param(behaviour, k):
    """A light parameter word as a script leaves it: mostly unset or a float in the behaviour's range."""
    roll = r.random()
    if roll < 0.45:
        return UNSET
    if k == 9:
        return 0
    if roll < 0.5:
        return r.choice([0, 1, 2, 5])            # an int a script passed
    if roll < 0.55:
        return bits(r.choice([0.0, -0.5, 3.0]))
    return bits(rf(0.0, 1.5) if k not in (4, 5, 11, 12) else rf(0.0, 12.0))


mixer = image.alloc(0x19c)
light = image.alloc(0x400)
parent = image.alloc(0x400)


def setup_mixer():
    image.write(mixer, b'\0' * 0x19c)
    image.w32(mixer, light)
    image.w32(mixer + CHANNEL + 0x8c, mixer)
    image.w32(mixer + 0x94 + 0x8c, mixer)
    image.w32(mixer + 0x188, parent)


def channel_words():
    words = list(struct.unpack('<35I', image.read(mixer + CHANNEL, 35 * 4)))
    words[0] &= 0xff
    words[9] = index_of.get(words[9], 0x7fffffff) & 0xffffffff
    return words


def write_channel(words):
    data = list(words)
    data[9] = table[data[9]] if data[9] != 0xffffffff else 0
    image.write(mixer + CHANNEL, struct.pack('<35I', *data))


behaviour_rows = []
for behaviour in [0, 1, 2, 3, 4, 5, 6, 8, 9, 10, 11]:
    for sequence in range(SEQUENCES):
        setup_mixer()
        image.write(light, b'\0' * 0x400)
        image.write(parent, b'\0' * 0x400)
        intensity = r.choice([0.0, 0.3, 1.0, rf(0.0, 2.0), rf(0.0, 2.0)])
        color = [rf(0, 1) for _ in range(3)] + [float(r.randrange(101))]
        params = [param(behaviour, k) for k in range(24)]
        state = 0 if r.random() < 0.8 else r.randrange(12)
        nxt = 0 if r.random() < 0.8 else r.randrange(8)
        words = [0] + [bits(c) for c in color] + [bits(intensity), bits(rf(0, 500)), bits(rf(0, 60)), bits(rf(0, 90)),
                                                  behaviour & 0xffffffff] + params + [(state & 0xffff) | (nxt << 16)]
        u = [struct.unpack('<I', bytes(r.randrange(256) for _ in range(3)) + bytes([r.randrange(101)]))[0],
             bits(r.choice([intensity, 0.0, rf(0, 2)])), bits(rf(0, 500)), bits(rf(-0.2, 1)), bits(rf(-0.2, 1)), 1]
        on_model, off_model = r.choice([0, r.randrange(1, 300)]), r.choice([0, r.randrange(1, 300)])
        parent_index = r.randrange(0, 300)
        seed = r.getrandbits(32)
        time = r.randrange(1000, 200000)
        dominant = r.random() < 0.8
        for frame in range(12):
            write_channel(words)
            image.write(light + LIGHT_U, struct.pack('<6I', *u))
            image.write(mixer + 0x17a, struct.pack('<hh', on_model, off_model))
            image.write(parent + INDEX, struct.pack('<h', parent_index))
            image.w32(SEED, seed)
            image.w32(cg + CG_TIME, time)
            sound_calls.clear()
            image.call(table[words[9]], args=(mixer, mixer + CHANNEL, cg, 1 if dominant else 0))
            out_words = channel_words()
            out_u = list(struct.unpack('<6I', image.read(light + LIGHT_U, 24)))
            out_parent = struct.unpack('<h', image.read(parent + INDEX, 2))[0] & 0xffff
            out_seed = image.r32(SEED)
            behaviour_rows.append([behaviour, int(dominant), time, seed] + words + u + [parent_index, on_model, off_model] +
                                  out_words + out_u + [out_parent, out_seed, len(sound_calls)])
            words, u, parent_index, seed = out_words, out_u, out_parent, out_seed
            if words[9] == 0xffffffff:
                break
            # The behaviour that replaced itself (explode_then_flicker -> fire_flicker) keeps running on the next frame.
            time += r.choice([0, 16, 33, 50, 100, r.randrange(0, 400), r.randrange(0, 3000)])
            if r.random() < 0.1:
                dominant = not dominant

robot_rows = []
for case in range(SEQUENCES * 8):
    setup_mixer()
    p = [r.choice([UNSET, bits(rf(0, 3)), bits(rf(0, 3)), r.randrange(5)]) for _ in range(4)]
    state = r.choice([0, 0, 2, 2, 1, 3])
    active = r.choice([0, 1])
    start = r.randrange(0, 100000)
    time = r.randrange(1000, 200000)
    if state == 2 and r.random() < 0.5:
        p[2] = (time + r.randrange(-2000, 2000)) & 0xffffffff
    seed = r.getrandbits(32)
    image.write(mixer + 0x148, struct.pack('<4I', *p))
    image.write(mixer + 0x158, struct.pack('<I', state))
    image.write(mixer + 0x12c, bytes([active]))
    image.w32(mixer + 0x130, start)
    image.w32(SEED, seed)
    image.w32(cg + CG_TIME, time)
    image.call(ROBOT, args=(mixer, cg))
    robot_rows.append(p + [state, active, start, time, seed, image.r32(mixer + 0x150), image.r32(mixer + 0x158),
                           image.read(mixer + 0x12c, 1)[0], image.r32(mixer + 0x130), image.r32(SEED)])


def trajectory(angles):
    kind = r.choice([0, 0, 1, 10, 14, 3, 4])
    t = r.randrange(0, 60000)
    duration = r.choice([0, r.randrange(1, 5000)])
    base = [r.choice([0.0, 90.0, rf(-180, 180), rf(-720, 720)]) for _ in range(3)]
    delta = [rf(-90, 90) for _ in range(3)]
    return [kind, t, duration] + [bits(x) for x in base] + [bits(x) for x in delta]


def write_trajectory(at, words):
    data = bytearray(36)
    data[0] = words[0]
    struct.pack_into('<Ii', data, 4, words[1] & 0xffffffff, words[2])
    struct.pack_into('<6I', data, 12, *words[3:9])
    image.write(at, data)


def read_trajectory(at):
    data = image.read(at, 36)
    return [data[0]] + list(struct.unpack_from('<ii6I', data, 4))


rotate_rows = []
frames = random.Random(0x55ca9d)   # the rows' frametime (bgs.time = time - frametime), apart from r
for case in range(SEQUENCES * 12):
    setup_mixer()
    image.write(light, b'\0' * 0x400)
    rotate = r.choice([0.0, rf(0.05, 10), rf(0.05, 10), 1.0, -2.0])
    time = r.randrange(1000, 100000)
    end = r.choice([0, time - r.randrange(1, 5000), time, time + r.randrange(1, 5000)])
    angles = [r.choice([0.0, rf(-180, 180), rf(-720, 720)]) for _ in range(3)]
    apos = trajectory(True)
    apos[1] = (time - r.randrange(0, 6000)) & 0xffffffff
    index = r.randrange(LIGHTS)
    image.wf(light + POSE_ANGLES, *angles)
    write_trajectory(light + APOS, apos)
    image.write(light + INDEX, struct.pack('<h', index))
    image.wf(light + LIGHT_U + 4, 1.0)
    image.wf(mixer + 0x140, rotate)
    image.w32(mixer + 0x144, end)
    bgs_time = time - frames.choice([0, frames.randrange(1, 101), frames.randrange(1, 101), frames.randrange(101, 1001)])
    image.w32(cg + CG_TIME, time)
    image.w32(cg + CG_BGS_TIME, bgs_time)   # the previous frame's cg.time (CG_DrawActiveFrame 0055ca9d)
    out = cg + CG_PRIMARY_LIGHTS + index * GFX_LIGHT
    image.write(out, struct.pack('<%dI' % (GFX_LIGHT // 4), *([SENTINEL] * (GFX_LIGHT // 4))))
    image.wf(out + 0x50, rf(-1, 1))   # read by SpotLightViewMatrix only
    image.call(SPINNER, args=(cg, mixer, time))
    rotate_rows.append([bits(rotate), end & 0xffffffff, time, bgs_time] + [bits(a) for a in angles] + apos + [index] +
                       [image.r32(mixer + 0x144)] + read_trajectory(light + APOS) + image.rbits(out + 0x14, 3))

model_rows = []
for case in range(SEQUENCES * 8):
    setup_mixer()
    image.write(light, b'\0' * 0x400)
    image.write(parent, b'\0' * 0x400)
    state = r.randrange(5)
    on_model, off_model = r.randrange(1, 300), r.choice([0, r.randrange(1, 300)])
    intensity = r.choice([0.3, 0.0, 1.0, rf(0, 1), f32(0.29999998)])
    image.wf(light + LIGHT_U + 4, intensity)
    image.wf(light + POSE_ANGLES, rf(-180, 180), rf(-720, 720), rf(-180, 180))
    image.wf(parent + 0x2c, rf(-1000, 1000), rf(-1000, 1000), rf(-1000, 1000), rf(-180, 180), rf(-180, 180), rf(-180, 180))
    model = 0
    if r.random() < 0.6:
        model = image.alloc(0x400)
        image.wf(model + POSE_ANGLES, rf(-180, 180), rf(-180, 180), rf(-180, 180))
    image.write(mixer + 0x15c, struct.pack('<hhh', state, on_model, off_model))
    image.w32(mixer + 0x16c, parent)
    image.w32(mixer + 0x170, model)
    deleted.clear(); created.clear(); fresh.clear()
    image.call(SPINNER, args=(cg, mixer, r.randrange(1000, 100000)))
    current = image.r32(mixer + 0x170)
    out_angles = image.rbits(current + POSE_ANGLES, 3) if current else [0, 0, 0]
    apos_written = int(bool(current) and read_trajectory(current + APOS)[3:6] == out_angles)
    model_rows.append([state, on_model, off_model, bits(intensity), int(model != 0)] +
                      (image.rbits(model + POSE_ANGLES, 3) if model else [0, 0, 0]) +
                      image.rbits(light + POSE_ANGLES, 3) + image.rbits(parent + 0x38, 3) +
                      [struct.unpack('<h', image.read(mixer + 0x15c, 2))[0] & 0xffff, len(deleted),
                       created[0][0] if created else 0, int(current != 0), int(current != 0 and current not in (model,))] +
                      out_angles + [apos_written])


def emit(f, name, rows):
    f.write('    internal static readonly uint[][] %s = [\n' % name)
    for row in rows:
        f.write('        [' + ', '.join('0x%08xu' % (v & 0xffffffff) for v in row) + '],\n')
    f.write('    ];\n')


with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/ViewOracle/client_mixer_light_oracle.py (unicorn over the t6mp.exe mixer light routines).\n')
    f.write('// Behaviours row: behaviour dominant time seed | channel[35] | u[6] | parentIndex onModel offModel |\n')
    f.write('//   channel[35] | u[6] | parentIndex seed soundCalls. Channel words: paused, color[4], intensity, radius,\n')
    f.write('//   fovInner, fovOuter, behaviour (-1 none), p[24], state | nextState << 16.\n')
    f.write('// Robot row: p[4] state active start time seed | p[2] state active start seed.\n')
    f.write('// Rotate row: rotateTime nextRotateEndTime time bgsTime poseAngles[3] apos[9] index | nextRotateEndTime apos[9] dir[3]\n')
    f.write('//   (dir 0x%08x: not written).\n' % SENTINEL)
    f.write('// Models row: state on off intensity hasModel modelAngles[3] lightAngles[3] parentAngles[3] | state deletes\n')
    f.write('//   createdModel hasModel replaced modelAngles[3] aposWritten.\n')
    f.write('namespace T6.Game;\n')
    f.write('internal static class T6ClientMixerLightOracle\n{\n')
    f.write('    internal const uint NotWritten = 0x%08xu;\n' % SENTINEL)
    emit(f, 'Behaviours', behaviour_rows)
    emit(f, 'Robot', robot_rows)
    emit(f, 'Rotate', rotate_rows)
    emit(f, 'Models', model_rows)
    f.write('}\n')
print('client mixer light oracle: %d behaviour, %d robot, %d rotate, %d model rows -> %s' %
      (len(behaviour_rows), len(robot_rows), len(rotate_rows), len(model_rows), OUT))
