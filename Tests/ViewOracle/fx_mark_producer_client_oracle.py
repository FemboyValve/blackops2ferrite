"""Observe original mark request creation without replacing any instructions.

00815a00 and all of its called visual/color/rotation routines execute unchanged.
One read-only observation at 008158b0 records the request. Actual ImpactMark
returns through its noMarks gate, so this proves producer math/material/context,
not receiver clipping, renderer publication, or GPU acceptance.
"""
import hashlib
import json
import os
import struct
import sys
from pathlib import Path
sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage, T6MP
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EAX, UC_X86_REG_EDI


def run():
    t = T6mpImage()
    # Original static math initializer input: XYZD byte permutation. The retail
    # read-only constant at00c82b50 is copied into its initialized global owner;
    # this is data preparation, not an instruction replacement or color hook.
    t.write(0x2a0fbf0, t.read(0xc82b50, 16))
    definition, appearance, pairs = t.alloc(292), t.alloc(96), t.alloc(24)
    frame, offset, marks = t.alloc(28), t.alloc(12), t.alloc(0x26630)
    t.w32(0x21b29e8, marks); t.write(marks + 0x26618, b'\x01')
    t.write(definition + 0xb8, b'\x0b\x03\x00\x01')
    t.w32(definition + 0xc0, appearance); t.w32(definition + 0xc4, pairs)
    for i in range(6): t.w32(pairs + i * 4, 0x1000 + i)
    t.wf(frame, 0, 0, 0, 1, 7, 8, 9)
    seen = []

    def observe(uc, address, size, user):
        if address != 0x8158b0: return
        sp = uc.reg_read(UC_X86_REG_ESP)
        args = t.rbits(sp + 4, 10)
        seen.append(dict(world=args[0], model=args[1], rotationBits=args[3], color=t.r32(args[4]),
            radiusBits=args[5], entity=args[7], fade=t.rbits(args[8], 2), viewmodel=bool(args[9]),
            origin=t.rbits(uc.reg_read(UC_X86_REG_EAX), 3), localClient=uc.reg_read(UC_X86_REG_EDI)))
    t.uc.hook_add(UC_HOOK_CODE, observe, begin=0x8158b0, end=0x8158b0)
    rows = []
    for index in range(96):
        seed = (index * 17) % 479
        base = [0x80604020 + index, .125, -.375, 4 + index / 16, 7, 1]
        alternate = [0xffc08040 - index, .75, .5, 3, 5, 2]
        for sample in range(2):
            t.w32(appearance + sample * 48, base[0]); t.wf(appearance + sample * 48 + 4, *base[1:])
            t.w32(appearance + sample * 48 + 24, alternate[0]); t.wf(appearance + sample * 48 + 28, *alternate[1:])
        life_base = [0, 1, 2, 500, 500, 500][index % 6]
        life_amplitude = [0, 1, 17, 0, 200, 900][index % 6]
        fade = [0, 0, 2, 100, 500, 999][index % 6]
        t.w32(definition + 48, life_base); t.w32(definition + 52, life_amplitude)
        t.write(definition + 264, struct.pack('<H', fade))
        rotation = [.125 + index / 32, .75]
        t.wf(definition + 144, *rotation)
        before = len(seen)
        t.call(0x815a00, [0, frame, offset, 23 + index, index & 1], regs={'esi': definition, 'eax': seed})
        assert len(seen) == before + 1
        rows.append(dict(seed=seed, base=base, alternate=alternate, life=[life_base, life_amplitude],
            alphaFade=fade, initialRotation=rotation, expected=seen[-1]))
    target = Path(__file__).parent / 'Data/fx_mark_producer_client.json'
    target.write_text(json.dumps(dict(imageSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),
        routines=['00815a00', '008158b0', '004c4730'], instructionPatches=[],
        observations=[dict(address='008158b0', readOnly=True)],
        initializedGlobals=[dict(target='02a0fbf0', source='00c82b50', bytes=16)],
        receiverGate='actual noMarks=true', cases=rows), indent=2))
    print(f'{len(rows)} unchanged complete client mark producers; one read-only request observer; actual noMarks gate.')


if __name__ == '__main__': run()
