"""Execute the real retail path-motion owners, without managed formulas or hooks.

python path_motion_oracle.py <output.json>
T6_VEHICLE_PATH_MOTION_ORACLE=<output.json> then HUD suite vehicle-path-motion.
MP follow bytes match ZM 006c1de0 exactly; transition matches ZM 00861040.
Both identities are recorded in build/t6-transit-20261008/research-loading/retail-follow.txt.
"""
import base64
import hashlib
import json
import os
import random
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP

OFFSETS = [0x114, 0x118, 0x11c, 0x124, 0x128, 0x12c, 0x130, 0x14c, 0x150]


def blob(value):
    return base64.b64encode(value).decode('ascii')


def main():
    rng = random.Random(20261008)
    image = T6mpImage()
    veh, definition, origin, angles = [image.alloc(size) for size in (0x780, 0xa2c, 12, 12)]
    image.w32(0x326abe8, definition)
    cases = []

    def emit(name, kind, before, vehicle_type, fields, new_origin, new_angles, auto=False, override=0):
        image.write(veh, before)
        image.write(definition, bytes(0xa2c))
        image.write(definition + 4, struct.pack('<h', vehicle_type))
        for at, value in zip(OFFSETS, fields):
            image.wf(definition + at, value)
        image.wf(origin, *new_origin)
        image.wf(angles, *new_angles)
        if kind == 0:
            image.call(0x5f7770, (veh + 0x1b0, definition, origin, angles, int(auto),
                struct.unpack('<I', struct.pack('<f', override))[0]))
        else:
            image.call(0x862190, (origin,), {'esi': veh, 'edi': angles})
        cases.append(dict(Name=name, Kind=kind, Type=vehicle_type, Fields=fields,
            Before=blob(before), After=blob(image.read(veh, 0x780)),
            Origin=new_origin, Angles=new_angles, Auto=auto, Override=override,
            OriginAfter=image.rf(origin, 3), AnglesAfter=image.rf(angles, 3)))

    for vehicle_type in range(7):
        for auto in (False, True):
            for override in (-10., 0., 88., 176.):
                for sample in range(3):
                    before = bytearray(0x780)
                    # Every physics word is initialized independently: compare all bytes, including untouched fields.
                    for at in range(0x1b0, 0x2c8, 4):
                        struct.pack_into('<f', before, at, rng.uniform(-50, 50))
                    struct.pack_into('<3f', before, 0x1c8, 20, [0, 90, 179][sample], -20)
                    old_origin = struct.unpack_from('<3f', before, 0x1b0)
                    new_origin = list(old_origin) if sample == 0 else [x + rng.uniform(-1, 1) for x in old_origin]
                    fields = [800., 400., 176., 1000., 20000., 10., 10., 1., 1.]
                    emit(f'type{vehicle_type}-auto{auto}-accel{override}-sample{sample}', 0, before,
                        vehicle_type, fields, new_origin, [100., -179., -100.], auto, override)
    for remaining, maximum in [(0., 1.), (-1., 1.), (.025, 1.), (.05, 1.), (.5, 1.), (2., 1.), (1., -1.), (1., 0.)]:
        before = bytearray(0x780)
        struct.pack_into('<2f', before, 1368, remaining, maximum)
        struct.pack_into('<6f', before, 1376, 10, -20, 40, 360, -720, 90)
        emit(f'transition-{remaining}-{maximum}', 1, before, 6, [800., 400., 176., 1000., 20000., 10., 10., 1., 1.],
            [1., 2., 3.], [350., 10., 20.])
    with open(sys.argv[1], 'w', encoding='utf-8') as output:
        json.dump(dict(ImageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(), Cases=cases), output, indent=2)
    print(f'{len(cases)} unchanged-retail path-motion cases written to {sys.argv[1]}')


if __name__ == '__main__':
    main()
