"""Retail differential for the cgame vision set machine (Source/BlackOps2CSharp/Client/T6ClientVisionSetMachine.cs).

The unchanged t6mp.exe routines run in unicorn over the client's own cg layout:

  LerpFloat                 0x007d8a10  (style in eax; from, to, fraction on the stack; result in xmm0)
  UpdateVarsLerpCustom      0x007d8be0  (stack: fraction, from, lerpData, result; `to` in edi)
  UpdateVarsLerp            0x007d90f0  (time in ecx; stack: from, to, lerpData, result)
  CG_VisionSetStartLerp_To  0x00592180  (localClientNum, mode, style, nameTo, duration)
  CG_VisionSetLerp_To       0x006bb7e0  (localClientNum, mode, style, nameTo, nameFrom, lerpFraction)
  CG_VisionSetsUpdate       0x0044dc10  (the whole frame update: every mode, the flare ratio limiter)

No hooks and no patches. What is not the client's:
  * the vision files: every named set is already in the client's own preloaded cache (cg + 0x7caf8 records,
    cg + 0x7d9f8 names), so GetVisionSet (0x007d8940) answers from it and never reaches the file loader (a failed
    load is exercised with the empty name, GetVisionSet's own early return);
  * the two flare limiter dvars (0x010aa268 / 0x010ac148) are harness dvar_t records;
  * CG_VisionSetsUpdate's flare perk test runs BG_GetViewmodelWeaponIndex (0x00625770) and BG_WeaponHasPerk
    (0x00449d90) over a zeroed snapshot player state and a zeroed weapon variant table: page 0 is mapped and zero, so
    the weapon is 0 and has no perk. The perk branch itself is driven through the player state's own perk bit.
Records come from record(seed) below (the C# suite builds the same bytes); the field-loop results are stored as hex,
the cg mode records of the last three families as SHA-256. Floats are
compared as bit patterns.
"""
import hashlib
import json
import os
import random
import struct

from unicorn.x86_const import UC_X86_REG_XMM0

from t6mp_image import T6mpImage, T6MP

FIELDS = [(0, 0), (4, 3), (20, 3), (36, 3), (52, 3), (68, 3), (84, 3), (100, 3), (116, 3), (132, 3), (148, 3), (164, 3),
          (180, 3), (196, 3), (212, 3), (228, 3), (244, 3), (260, 3), (276, 3), (292, 3), (308, 3), (324, 3), (340, 3),
          (356, 3), (432, 0), (436, 1), (440, 1), (372, 4), (376, 0), (380, 1), (384, 1), (388, 2), (400, 2), (412, 2),
          (424, 1), (428, 1), (444, 1), (448, 1), (452, 1), (456, 1), (460, 3), (476, 1)]
CG_TIME = 0x4808c
PRELOADED, PRELOADED_NAME = 0x7caf8, 0x7d9f8
FROM, TO, CURRENT, LERP = 0x7dbf8, 0x7eaf8, 0x7f9f8, 0x808f8
NAME_NAKED, NAME_FLARE, FLARE_LAST = 0x80978, 0x80a38, 0x80b50
# VISION_ORACLE_FULL=1 stores the mode records as hex instead of their SHA-256 (to find a differing field).
FULL = os.environ.get('VISION_ORACLE_FULL') == '1'


def record(seed):
    """A finite 480-byte vision record: every float is a multiple of 1/16 in [-125, 125]."""
    data = bytearray(480)
    for offset, kind in FIELDS:
        count = {0: 1, 1: 1, 2: 3, 3: 4, 4: 1}[kind]
        for component in range(count):
            at = offset + component * 4
            h = (seed * 2654435761 + at * 40503) & 0xffffffff
            if kind == 0:
                data[at] = h >> 9 & 1
            elif kind == 4:
                struct.pack_into('<I', data, at, h)
            else:
                struct.pack_into('<f', data, at, ((h >> 7) % 4001 - 2000) / 16.0)
    return bytes(data)


def bits(value):
    return struct.unpack('<I', struct.pack('<f', value))[0]


def run():
    image = T6mpImage()
    image.uc.mem_map(0, 0x1000)
    cg = image.alloc(0x82000)
    image.w32(0x113f18c, cg)
    rng = random.Random(0x7d8be0)
    out = {'imageSha256': hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(), 'hooks': [], 'patches': []}

    # ---- LerpFloat ----
    rows = []
    fractions = [0.0, 0.25, 0.5, 0.49999997, 0.50000006, 0.75, 1.0, -0.25, 1.5, 1e-7, 0.33333334]
    for index in range(1200):
        style = index % 8
        a = rng.uniform(-200, 200) if index % 5 else float(rng.randrange(-8, 9))
        b = rng.uniform(-200, 200) if index % 7 else float(rng.randrange(-8, 9))
        f = fractions[index % len(fractions)] if index % 3 == 0 else rng.uniform(-0.1, 1.1)
        fa, fb, ff = bits(a), bits(b), bits(f)
        image.call(0x7d8a10, (fa, fb, ff), regs={'eax': style})
        rows.append([style, fa, fb, ff, image.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff])
    out['lerpFloat'] = rows

    scratch = image.alloc(480 * 3 + 16)
    p_from, p_to, p_result, p_lerp = scratch, scratch + 480, scratch + 960, scratch + 1440

    # ---- UpdateVarsLerpCustom ----
    rows = []
    for index in range(56):
        style = index % 7
        f = [0.0, 0.5, 1.0, 0.49999997][index % 4] if index % 2 == 0 else rng.uniform(-0.1, 1.1)
        seeds = (rng.randrange(1 << 30), rng.randrange(1 << 30), rng.randrange(1 << 30))
        image.write(p_from, record(seeds[0])); image.write(p_to, record(seeds[1])); image.write(p_result, record(seeds[2]))
        image.write(p_lerp, struct.pack('<iifi', 111, 222, 0.125, style))
        image.call(0x7d8be0, (bits(f), p_from, p_lerp, p_result), regs={'edi': p_to})
        assert image.read(p_lerp, 16) == struct.pack('<iifi', 111, 222, 0.125, style)
        rows.append(dict(style=style, fraction=bits(f), seeds=seeds, result=image.read(p_result, 480).hex()))
    out['custom'] = rows

    # ---- UpdateVarsLerp ----
    rows = []
    for index in range(70):
        style = index % 7
        start, duration = rng.randrange(0, 5000), rng.choice([1, 50, 1000, 3000])
        time = start + [0, duration // 2, duration, duration + 1, -5, duration // 3, duration * 2][index // 7 % 7]
        seeds = (rng.randrange(1 << 30), rng.randrange(1 << 30), rng.randrange(1 << 30))
        image.write(p_from, record(seeds[0])); image.write(p_to, record(seeds[1])); image.write(p_result, record(seeds[2]))
        image.write(p_lerp, struct.pack('<iifi', start, duration, 0.0, style))
        image.call(0x7d90f0, (p_from, p_to, p_lerp, p_result), regs={'ecx': time})
        lerp = struct.unpack('<iiIi', image.read(p_lerp, 16))
        rows.append(dict(style=style, time=time, start=start, duration=duration, seeds=seeds,
                         result=image.read(p_result, 480).hex(), lerpAfter=list(lerp)))
    out['lerp'] = rows

    def reset_cg():
        image.write(cg, bytes(0x82000))
        for slot, name in enumerate([b'default', b'flare', b'alpha', b'beta']):
            image.write(cg + PRELOADED_NAME + slot * 64, name + b'\0')
            image.write(cg + PRELOADED + slot * 480, record(1000 + slot))

    names = {}
    for name in (b'default', b'flare', b'alpha', b'beta', b''):
        names[name] = image.alloc(64)
        image.write(names[name], name + b'\0')

    def mode_state(mode):
        lerp = struct.unpack('<iiIi', image.read(cg + LERP + mode * 16, 16))
        digest = lambda base: hashlib.sha256(image.read(cg + base + mode * 480, 480)).hexdigest() if not FULL else             image.read(cg + base + mode * 480, 480).hex()
        return dict(current=digest(CURRENT), fromRecord=digest(FROM), to=digest(TO), lerp=list(lerp))

    # ---- CG_VisionSetStartLerp_To / CG_VisionSetLerp_To ----
    rows = []
    for index in range(36):
        reset_cg()
        mode = index % 8
        style_before = [0, 1, 3, 6][index // 8 % 4]
        duration = [0, -5, 1, 2500][index % 4]
        name = [b'alpha', b'beta', b'default', b''][index // 4 % 4]
        time = 4000 + index
        image.w32(cg + CG_TIME, time)
        image.write(cg + CURRENT + mode * 480, record(2000 + index))
        image.write(cg + FROM + mode * 480, record(3000 + index))
        image.write(cg + TO + mode * 480, record(4000 + index))
        image.write(cg + LERP + mode * 16, struct.pack('<iifi', 7, 9, 0.75, style_before))
        result = image.call(0x592180, (0, mode, 2 + index % 2, names[name], duration)) & 0xff
        rows.append(dict(mode=mode, styleBefore=style_before, style=2 + index % 2, name=name.decode(), duration=duration,
                         time=time, index=index, result=result, after=mode_state(mode)))
    out['startLerp'] = rows

    rows = []
    for index in range(24):
        reset_cg()
        mode = [0, 1, 7][index % 3]
        to_name = [b'alpha', b'beta', b'', b'alpha'][index % 4]
        from_name = [b'beta', b'default', b'alpha', b''][index % 4]
        f = [0.25, -0.5, 1.5, 1.0, 0.0, 0.6][index % 6]
        image.write(cg + CURRENT + mode * 480, record(2000 + index))
        image.write(cg + FROM + mode * 480, record(3000 + index))
        image.write(cg + TO + mode * 480, record(4000 + index))
        image.write(cg + LERP + mode * 16, struct.pack('<iifi', 7, 9, 0.75, 3))
        result = image.call(0x6bb7e0, (0, mode, 6, names[to_name], names[from_name], bits(f))) & 0xff
        rows.append(dict(mode=mode, to=to_name.decode(), fromName=from_name.decode(), fraction=bits(f), index=index,
                         result=result, after=mode_state(mode)))
    out['lerpTo'] = rows

    # ---- CG_VisionSetsUpdate ----
    snap = image.alloc(0x4000)
    increase, decrease = image.fake_dvar(2, 0.02), image.fake_dvar(2, 0.01)
    image.w32(0x10aa268, increase); image.w32(0x10ac148, decrease)
    rows = []
    for index in range(40):
        reset_cg()
        image.write(snap, bytes(0x4000))
        image.w32(cg + 0x24, snap)
        time = 10000 + index * 37
        image.w32(cg + CG_TIME, time)
        naked = [b'default', b'alpha', b''][index % 3]
        image.write(cg + NAME_NAKED, naked + b'\0')
        image.write(cg + NAME_FLARE, [b'flare', b''][index // 20] + b'\0')
        perk = index % 5 == 4
        ratio = [0.0, 1.0, 0.5, 0.015, 0.3][index % 5]
        last = [0.0, 0.5, 1.0, 0.004, 0.25, 0.3][index % 6]
        inc, dec = [(0.02, 0.01), (0.5, 0.5), (0.0, 0.0), (1.0, 0.25)][index % 4]
        image.wf(increase + 0x18, inc); image.wf(decrease + 0x18, dec)
        image.w32(snap + 0x558, 1 << 0x1a if perk else 0)
        image.wf(snap + 0x5ec, ratio)
        image.wf(cg + FLARE_LAST, last)
        styles = []
        for mode in range(8):
            style = rng.randrange(7)
            start = time - rng.randrange(0, 3000)
            duration = rng.choice([1, 500, 2000, 6000])
            fraction = rng.choice([0.0, 0.25, 0.5, 0.8, 1.0])
            image.write(cg + CURRENT + mode * 480, record(index * 100 + mode))
            image.write(cg + FROM + mode * 480, record(index * 100 + 10 + mode))
            image.write(cg + TO + mode * 480, record(index * 100 + 20 + mode))
            image.write(cg + LERP + mode * 16, struct.pack('<iifi', start, duration, fraction, style))
            styles.append([start, duration, bits(fraction), style])
        image.call(0x44dc10)
        name_after = image.read(cg + NAME_NAKED, 64).split(b'\0')[0].decode()
        rows.append(dict(index=index, time=time, naked=naked.decode(), flare=['flare', ''][index // 20], perk=perk,
                         ratio=bits(ratio), last=bits(last), increase=bits(inc), decrease=bits(dec), lerp=styles,
                         nakedAfter=name_after, lastAfter=image.rbits(cg + FLARE_LAST)[0],
                         after=[mode_state(mode) for mode in range(8)]))
    out['update'] = rows

    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_vision_lerp.json')
    with open(target, 'w') as handle:
        json.dump(out, handle, separators=(',', ':'))
    print('%d LerpFloat, %d custom, %d timed, %d start, %d lerp-to and %d frame-update vision cases written; no hooks or patches'
          % (len(out['lerpFloat']), len(out['custom']), len(out['lerp']), len(out['startLerp']), len(out['lerpTo']), len(out['update'])))


if __name__ == '__main__':
    run()
