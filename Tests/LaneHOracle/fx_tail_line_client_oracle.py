"""Unchanged actual client tail/line basis and center construction.

Actual draw-handler table00c70348 types3/4 resolves0080d570/0080da30.
Those culled handlers call these no-cull bodies after normalizing velocity.
Only the common quad-generation boundary0080bb50 is intercepted; culling,
velocity sampling and full renderer publication are outside this fixture.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP

for kind, function in [(3, 0x80d330), (4, 0x80d7f0)]:
    for axis, camera_origin in [((.6, 0, .8), (7, 11, 19)),
                                ((1, 0, 0), (10, 3, 5)),
                                ((0, 0, 0), (7, 11, 19))]:
        t = T6mpImage()
        draw, state, velocity, camera = [t.alloc(n) for n in (0x90, 0x90, 12, 0x100)]
        t.w32(draw + 0x38, camera)
        t.wf(camera, *camera_origin)
        t.wf(state + 0x4c, 2, 3, 5)
        t.wf(state + 0x5c, 4)
        t.wf(velocity, *axis)
        captured = []

        def capture(uc, address, size, data):
            if address != 0x80bb50:
                return
            sp = uc.reg_read(UC_X86_REG_ESP)
            args = [t.r32(sp + 4 + i * 4) for i in range(7)]
            captured.append(t.rbits(state + 0x4c, 3) +
                            sum((t.rbits(args[i], 3) for i in (4, 5, 6)), []))
            uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
            uc.reg_write(UC_X86_REG_ESP, sp + 4)

        t.uc.hook_add(UC_HOOK_CODE, capture)
        t.call(function, regs={'eax': state, 'ecx': velocity, 'esi': draw})
        assert len(captured) == 1
        if axis == (.6, 0, .8):
            center = ([0xbeccccd0, 0x40400000, 0x3fe66666] if kind == 3 else
                      [0x408ccccd, 0x40400000, 0x41033333])
            basis = [0xbf3372f3, 0xbef6be0f, 0x3f069636, 0x3f19999a, 0, 0x3f4ccccd,
                     0xbec564d9, 0x3f604fb0, 0x3e940ba3]
        elif axis == (1, 0, 0):
            center = ([0xc0000000, 0x40400000, 0x40a00000] if kind == 3 else
                      [0x40c00000, 0x40400000, 0x40a00000])
            basis = [0, 0, 0, 0x3f800000, 0, 0, 0, 0, 0]
        else:
            center, basis = [0x40000000, 0x40400000, 0x40a00000], [0] * 9
        assert captured[0] == center + basis, (kind, axis, captured)
        print(kind, axis, [hex(x) for x in captured[0]], 'PASS')
