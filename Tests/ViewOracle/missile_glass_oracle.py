"""Unchanged t6mp Missile_PenetrateGlass early branches; no hooks or patches.

The damage/retrace path is exercised by the managed suite against mounted Raid
collision. This oracle does not replace the retail damage or trace owners.
"""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    trace = image.alloc(0x2c)
    missile = image.alloc(0x31c)
    start = image.alloc(12)
    end = image.alloc(12)
    target = 0x21ef7c0 + 20 * 0x31c
    rows = []
    for hit_type, hit_id, take_damage, damage, speed in [
        (0, 0, 1, 50, 100), (1, 1022, 1, 50, 100),
        (1, 1023, 1, 50, 100), (2, 20, 1, 50, 100),
        (3, 20, 1, 50, 100), (4, 20, 1, 50, 100),
        (1, 20, 0, 50, 100), (1, 20, 1, 0, 100),
        (1, 20, 1, 50, 0), (1, 20, 1, 50, .999),
    ]:
        image.write(trace, bytes(0x2c))
        image.w32(trace + 0x1c, hit_type)
        image.w32(trace + 0x20, hit_id)
        image.wf(trace + 0x10, .25)
        image.write(target + 0x16f, bytes([take_damage]))
        image.write(missile + 0xc, bytes([3]))
        image.wf(missile + 0x24, speed, 0, 0)
        before_trace = image.read(trace, 0x2c)
        before_target = image.read(target, 0x31c)
        image.call(0x8321d0, [trace, start, end, damage, 0], regs={'edi': missile})
        assert image.read(trace, 0x2c) == before_trace
        assert image.read(target, 0x31c) == before_target
        rows.append(dict(hitType=hit_type, hitId=hit_id, takeDamage=take_damage,
                         damage=damage, speed=speed, unchanged=True))
    path = os.path.join(os.path.dirname(__file__), 'Data', 'missile_glass.json')
    with open(path, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], cases=rows), out, indent=2)
    print(f'{len(rows)} unchanged retail missile-glass transactions PASS; no hooks or patches')


if __name__ == '__main__':
    run()
