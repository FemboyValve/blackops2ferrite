"""Execute complete unchanged nearest-box and radius-distance client bodies.

Includes the actual AnglesToAxis body. No hooks, patched instructions, or
subsystem test doubles participate in these geometry transactions.
"""
import hashlib
import json
import os
import sys
from unicorn.x86_const import UC_X86_REG_XMM0
sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage, T6MP


def run():
    t = T6mpImage()
    ent, point, closest = t.alloc(0x31c), t.alloc(12), t.alloc(12)
    dobj, models, model, second_model = t.alloc(0x80), t.alloc(8), t.alloc(0xc4), t.alloc(0xc4)
    bounds_min, bounds_max = t.alloc(12), t.alloc(12)
    t.w32(dobj + 0x78, models)
    t.w32(models, model)
    t.w32(models + 4, second_model)
    t.wf(second_model + 0xac, -1000, -1000, -1000)
    t.wf(second_model + 0xb8, 1000, 1000, 1000)
    rows = []
    for angles in ([0, 0, 0], [0, 90, 0], [25, 47, -13]):
        for mins, maxs in (([-10, -20, -30], [10, 20, 30]), ([2, -17, -4], [14, 7, 26])):
            for origin in ([0, 0, 0], [60, 0, 0], [-60, 0, 0], [0, 60, 0],
                           [0, -60, 0], [0, 0, 60], [0, 0, -60], [80, 80, 80]):
                t.wf(ent + 0x100, *mins)
                t.wf(ent + 0x10c, *maxs)
                t.wf(ent + 0x134, 3, -2, 5)
                t.wf(ent + 0x140, *angles)
                t.wf(point, *origin)
                t.w32(ent + 0x164, 1)
                t.call(0x60dfd0, [ent, point, closest])
                result = t.rbits(closest, 3)
                t.call(0x82b610, regs={'eax': ent, 'esi': point})
                distance = t.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff
                t.wf(model + 0xac, *mins)
                t.wf(model + 0xb8, *maxs)
                t.call(0x5ca4d0, [dobj, bounds_min, bounds_max])
                rows.append(dict(mins=mins, maxs=maxs, angles=angles, position=[3, -2, 5],
                                 origin=origin, closest=result, distanceBits=distance,
                                 physicsMinBits=t.rbits(bounds_min, 3), physicsMaxBits=t.rbits(bounds_max, 3)))
    out = os.path.join(os.path.dirname(__file__), 'Data', 'destructible_box_point_client.json')
    with open(out, 'w') as f:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       routines=['0060dfd0', '0082b610', '004d01f0', '005ca4d0', '00463aa0'], hooks=[], cases=rows), f, indent=2)
    print(f'{len(rows)} unchanged complete box-point/radius transactions returned; no hooks')


if __name__ == '__main__':
    run()
