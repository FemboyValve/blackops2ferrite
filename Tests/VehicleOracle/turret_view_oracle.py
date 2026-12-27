"""Differential oracle for the turret camera (Docs/T6VehiclePort.md; Client/T6ClientTurretView.cs).

CG_CalcTurretViewValues (t6mp 007d63f0) runs isolated under unicorn (never the game) over random view states; the cases
and retail's results go to a file the hud suite `client-turret-view` replays bit for bit:

    python turret_view_oracle.py Data/turret_view_cases.tvo 400 5      (the committed fixture the suite finds by itself)
    python turret_view_oracle.py <cases.bin> [cases=400] [seed=1]

Real t6mp code: CG_CalcTurretViewValues, the view sway 00491830, AnglesSubtract 00403b30, DiffTrack 004ba190,
DiffTrackAngle 006ec080 (and the CRT floor), AnglesToAxis 004d01f0, the random -1..1 006bbe60.
Hooks: the dedicated test 00441060 answers 0; Com_GetClientDObj (005d2590) answers the case's "has a DObj";
CG_DObjGetWorldTagPos (00664930) writes the case's tag position and answers "has the tag"; Com_Error (004ecfd0) is
recorded and unwinds the call; BG_GetWeaponDef (005846f0) answers a definition holding the case's vProneOfs (+0x330),
horizViewJitter (+0x8cc) and vertViewJitter (+0x8d0); the sway settings reader (006e7ea0) writes the case's six
settings; rand (00a75028) answers the case's two values in order.

File: "TVO1", u32 count; per case 42 u32 in, 20 u32 out:
  in : eFlags, viewlocked, renderingThirdPerson, cg.time, hasDObj, hasTag, weapon, tag[3], ps.viewangles[3],
       refdefViewAngles[3], vProneOfs[3], horizViewJitter, vertViewJitter, sway settings[6] (maxAngle, lerpSpeed,
       pitchScale, yawScale, horizScale, vertScale), rand[2], then the state before: lastViewAngles[3] (01151124),
       swayOrigin[3] (01151118), swayAngles[3] (0115110c), lastTime (01151130), vieworg[3]
  out: vieworg[3], refdefViewAngles[3], lastViewAngles[3], swayOrigin[3], swayAngles[3], lastTime, comError,
       rand calls, 2 x 0
"""
import os
import random
import struct
import sys

sys.path.insert(0, os.environ.get('T6_VIEW_ORACLE_DIR',
                                  os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'ViewOracle')))
from t6mp_image import T6mpImage, SENTINEL  # noqa: E402
from unicorn import UC_HOOK_CODE  # noqa: E402
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX  # noqa: E402

CG_PTR, CG_ENTITIES = 0x113f18c, 0x1140878
IS_DEDICATED, GET_DOBJ, TAG_POS, COM_ERROR, WEAPON_DEF, SWAY_SETTINGS, RAND = \
    0x441060, 0x5d2590, 0x664930, 0x4ecfd0, 0x5846f0, 0x6e7ea0, 0xa75028
SWAY_ANGLES, SWAY_ORIGIN, LAST_ANGLES, LAST_TIME = 0x115110c, 0x1151118, 0x1151124, 0x1151130
ENTITY = 37


def fb(value):
    return struct.unpack('<I', struct.pack('<f', value))[0]


def main():
    out = sys.argv[1]
    cases = int(sys.argv[2]) if len(sys.argv) > 2 else 400
    rng = random.Random(int(sys.argv[3]) if len(sys.argv) > 3 else 1)
    img = T6mpImage()
    cg = img.alloc(0x90000)
    cents = img.alloc(0x380 * 64)
    weapdef = img.alloc(0x1000)
    img.w32(CG_PTR, cg)
    img.w32(CG_ENTITIES, cents)
    cent = cents + ENTITY * 0x380
    state = {}

    def ret(uc, value=None):
        sp = uc.reg_read(UC_X86_REG_ESP)
        if value is not None:
            uc.reg_write(UC_X86_REG_EAX, value)
        uc.reg_write(UC_X86_REG_EIP, img.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)

    def hook(uc, address, size, unused):
        sp = uc.reg_read(UC_X86_REG_ESP)
        if address == IS_DEDICATED:
            ret(uc, 0)
        elif address == GET_DOBJ:
            ret(uc, 0x1234 if state['dobj'] else 0)
        elif address == TAG_POS:
            if state['tag']:
                img.write(img.r32(sp + 16), struct.pack('<3I', *state['tagpos']))
            ret(uc, 1 if state['tag'] else 0)
        elif address == COM_ERROR:
            state['error'] = 1
            uc.reg_write(UC_X86_REG_EIP, SENTINEL)                                  # Com_Error does not return
        elif address == WEAPON_DEF:
            ret(uc, weapdef)
        elif address == SWAY_SETTINGS:
            for i in range(6):
                img.w32(img.r32(sp + 8 + i * 4), state['sway'][i])
            ret(uc)
        elif address == RAND:
            ret(uc, state['rand'][min(state['rands'], 1)])
            state['rands'] += 1

    for address in (IS_DEDICATED, GET_DOBJ, TAG_POS, COM_ERROR, WEAPON_DEF, SWAY_SETTINGS, RAND):
        img.uc.hook_add(UC_HOOK_CODE, hook, begin=address, end=address)

    def f(lo, hi):
        return fb(rng.uniform(lo, hi))

    def angle():
        return rng.choice([f(-180, 180), f(-89, 89), f(0, 360), f(-720, 720)])

    blob = bytearray(b'TVO1' + struct.pack('<I', cases))
    after = None
    time = 10000
    for n in range(cases):
        chained = after is not None and rng.random() < 0.8                          # a camera followed over frames
        eflags = rng.choice([0x100, 0x200, 0x300, 0x300, 0x300, 0])
        viewlocked = rng.choice([1, 1, 2, 2, 0])
        third = rng.choice([0, 0, 0, 1])
        if chained:
            time = time + rng.choice([0, 1, 8, 16, 16, 33, 50, 100, 299, 300, 301, 1000, -5])
        else:
            time = rng.randrange(1000, 500000)
        dobj = 0 if rng.random() < 0.05 else 1
        tag = 0 if rng.random() < 0.04 else 1
        weapon = rng.choice([0, 0x100, 1, 1, 1, 1])
        tagpos = [f(-4000, 4000) for _ in range(3)]
        if chained and rng.random() < 0.85:                                        # a turning view: a small step from the last
            last = struct.unpack('<3f', struct.pack('<3I', *after[6:9]))
            viewangles = [fb(last[0] + rng.uniform(-6, 6)), fb(last[1] + rng.uniform(-12, 12)), fb(last[2])]
        else:
            viewangles = [angle(), angle(), rng.choice([0, f(-20, 20)])]
        refdef = list(viewangles) if rng.random() < 0.9 else [angle(), angle(), angle()]
        prone = [f(-30, 30) for _ in range(3)]
        jitter = [rng.choice([0, f(0, 3)]), rng.choice([0, f(0, 3)])]
        sway = [rng.choice([f(0, 40), fb(30.0)]), rng.choice([f(0.5, 12), fb(6.0)]), f(0, 4), f(0, 4), f(0, 4), f(0, 4)]
        rands = [rng.randrange(0x8000), rng.randrange(0x8000)]
        if chained:
            before = list(after[6:15]) + [after[15]]
        else:
            before = [angle(), angle(), angle()] + [f(-3, 3) for _ in range(3)] + [angle(), angle(), f(-3, 3)] + \
                [rng.choice([time, time - 16, time - 50, time - 299, time - 300, time - 301, time + 4, 0]) & 0xffffffff]
        vieworg = [f(-4000, 4000) for _ in range(3)]

        img.write(cg + 0x480a8, bytes(0x600))
        img.w32(cg + 0x481a4, eflags)
        img.w32(cg + 0x48518, viewlocked)
        img.write(cg + 0x4851c, struct.pack('<h', ENTITY))
        img.w32(cg + 0x480a0, third)
        img.w32(cg + 0x4808c, time)
        img.write(cg + 0x482a0, struct.pack('<3I', *viewangles))
        img.write(cg + 0x648f0, struct.pack('<3I', *refdef))
        img.write(cg + 0x4d8c4, struct.pack('<3I', *vieworg))
        img.w32(cent + 0x1dc, ENTITY)
        img.w32(cent + 0x2c0, weapon)
        img.write(weapdef, bytes(0x1000))
        img.write(weapdef + 0x330, struct.pack('<3I', *prone))
        img.w32(weapdef + 0x8cc, jitter[0])
        img.w32(weapdef + 0x8d0, jitter[1])
        img.write(LAST_ANGLES, struct.pack('<3I', *before[0:3]))
        img.write(SWAY_ORIGIN, struct.pack('<3I', *before[3:6]))
        img.write(SWAY_ANGLES, struct.pack('<3I', *before[6:9]))
        img.w32(LAST_TIME, before[9])
        state.update(dobj=dobj, tag=tag, tagpos=tagpos, sway=sway, rand=rands, rands=0, error=0)
        img.call(0x7d63f0, [0])
        after = img.rbits(cg + 0x4d8c4, 3) + img.rbits(cg + 0x648f0, 3) + img.rbits(LAST_ANGLES, 3) + \
            img.rbits(SWAY_ORIGIN, 3) + img.rbits(SWAY_ANGLES, 3) + [img.r32(LAST_TIME), state['error'], state['rands'], 0, 0]
        blob += struct.pack('<7I', eflags, viewlocked, third, time & 0xffffffff, dobj, tag, weapon)
        blob += struct.pack('<3I', *tagpos) + struct.pack('<3I', *viewangles) + struct.pack('<3I', *refdef)
        blob += struct.pack('<3I', *prone) + struct.pack('<2I', *jitter) + struct.pack('<6I', *sway) + struct.pack('<2I', *rands)
        blob += struct.pack('<10I', *before) + struct.pack('<3I', *vieworg)
        blob += struct.pack('<20I', *after)
        if state['error']:
            after = None
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    with open(out, 'wb') as fh:
        fh.write(blob)
    print('%d cases -> %s' % (cases, out))


if __name__ == '__main__':
    main()
