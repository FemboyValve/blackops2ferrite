"""Unchanged ZM VEH_UpdatePathOffset including its real matrix, cosine and random callees.

python path_offset_oracle.py <output.json>
T6_VEHICLE_PATH_OFFSET_ORACLE=<output.json>; HUD suite vehicle-path-offset.
No hooks, managed expressions, patched bytes or engine/game launch.
"""
import base64
import hashlib
import json
import os
import random
import struct
import sys

RETAIL = 'E:/GhidraProj/ida-t6zm/t6zm.exe'
os.environ['T6MP_EXE'] = RETAIL
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

SHA256 = '293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce'
HOLDRAND = 0xd47834


def main():
    identity = hashlib.sha256(open(RETAIL, 'rb').read()).hexdigest()
    assert identity == SHA256, 'Unexpected retail image'
    image = T6mpImage()
    veh, definition, origin, angles = [image.alloc(n) for n in (0x780, 0xa2c, 12, 12)]
    rng = random.Random(2026100802)
    cases = []
    for vehicle_type in (0, 3, 4, 6):
        for flags in range(8):
            for path in (False, True):
                for sample in range(4):
                    before = bytearray(0x780)
                    # 4x3 transform with actual rotation and translation; identity is also exercised.
                    matrix = [1., 0., 0., 0., 1., 0., 0., 0., 1., 10., -30., 50.]
                    if sample % 2:
                        matrix = [0., 1., 0., -1., 0., 0., 0., 0., 1., 10., -30., 50.]
                    struct.pack_into('<i12f', before, 0x144, flags, *matrix)
                    struct.pack_into('<3f', before, 0x178, 10., -20., 5.)
                    struct.pack_into('<i', before, 0x2d0, int(path) * 2)
                    start = [10., -20., 30.]
                    direction = [[100., 70., 20.], [0., 0., 40.], [0., 0., 0.], [-77., 91., -29.]][sample]
                    struct.pack_into('<3f', before, 0x28, *start)
                    struct.pack_into('<3f', before, 0x40, *[a+b for a, b in zip(start, direction)])
                    struct.pack_into('<3f', before, 0x1b0, *start)
                    struct.pack_into('<3f', before, 0x184, 20., 10., 7.)
                    struct.pack_into('<3f', before, 0x190, -12., 3., 0.)
                    targets = [[1., -2., 0.], [-3., 0., 4.], [0., 1., -2.], [0., 0., 0.]][sample]
                    struct.pack_into('<3f', before, 0x19c, *targets)
                    rate = 1.
                    time = [0., .45, .975, 1.5][sample]
                    struct.pack_into('<2f', before, 0x1a8, rate, time)
                    seed = rng.randrange(0x100000000)
                    new_origin = [a+b for a, b in zip(start, direction)]
                    new_angles = [20., 30., 40.]
                    image.write(veh, before)
                    image.write(definition, bytes(0xa2c))
                    image.write(definition + 4, struct.pack('<h', vehicle_type))
                    image.wf(origin, *new_origin)
                    image.wf(angles, *new_angles)
                    image.w32(HOLDRAND, seed)
                    # Native NULL is exercised independently from a real angle output.
                    # Cross these independently: rotated transforms must also exercise angle output.
                    with_angles = (sample + flags) % 3 != 1
                    image.call(0x507a80, (veh, definition, origin, angles if with_angles else 0))
                    cases.append(dict(Name=f'type{vehicle_type}-flags{flags}-path{path}-sample{sample}',
                        Type=vehicle_type, Before=base64.b64encode(before).decode('ascii'),
                        After=base64.b64encode(image.read(veh, 0x780)).decode('ascii'),
                        Origin=new_origin, Angles=new_angles, WithAngles=with_angles,
                        OriginBits=image.rbits(origin, 3), AnglesBits=image.rbits(angles, 3),
                        Seed=seed, SeedAfter=image.r32(HOLDRAND)))
    # COMISS/JB at 00508144/00508153 returns on unordered input, preserving targets and the RNG.
    for name, remaining, rate in [('nan-time',float('nan'),1.), ('nan-rate',.25,float('nan')),
                                 ('both-nan',float('nan'),float('nan')), ('negative-time',-.5,1.)]:
        before = bytearray(0x780)
        struct.pack_into('<i',before,0x144,4)
        struct.pack_into('<3f',before,0x184,20.,10.,7.)
        struct.pack_into('<3f',before,0x190,-12.,3.,0.)
        struct.pack_into('<3f',before,0x19c,1.,-2.,0.)
        struct.pack_into('<2f',before,0x1a8,rate,remaining)
        image.write(veh,before)
        image.write(definition,bytes(0xa2c))
        image.write(definition+4,struct.pack('<h',4))
        image.wf(origin,100.,0.,0.)
        image.wf(angles,20.,30.,40.)
        image.w32(HOLDRAND,12345)
        image.call(0x507a80,(veh,definition,origin,angles))
        cases.append(dict(Name=name,Type=4,Before=base64.b64encode(before).decode('ascii'),
            After=base64.b64encode(image.read(veh,0x780)).decode('ascii'),Origin=[100.,0.,0.],
            Angles=[20.,30.,40.],WithAngles=True,OriginBits=image.rbits(origin,3),
            AnglesBits=image.rbits(angles,3),Seed=12345,SeedAfter=image.r32(HOLDRAND)))
    moves = []
    source, inverse, target, result = [image.alloc(48) for _ in range(4)]
    source_angles, destination_angles = [image.alloc(12) for _ in range(2)]
    for sample in range(12):
        node_origin = [rng.uniform(-1000, 1000) for _ in range(3)]
        node_angles = [rng.uniform(-179, 179) for _ in range(3)]
        dest = [rng.uniform(-1000, 1000) for _ in range(3)]
        dest_angles = [rng.uniform(-179, 179) for _ in range(3)]
        image.wf(source_angles, *node_angles)
        image.wf(destination_angles, *dest_angles)
        image.call(0x429360, (source_angles, source))
        image.wf(source + 36, *node_origin)
        image.call(0x5333d0, (source, inverse))
        image.call(0x429360, (destination_angles, target))
        image.wf(target + 36, *dest)
        image.call(0x4a4df0, (inverse, target, result))
        moves.append(dict(NodeOrigin=node_origin, NodeAngles=node_angles, Destination=dest,
            DestinationAngles=dest_angles, MatrixBits=image.rbits(result,12)))
    with open(sys.argv[1], 'w', encoding='utf-8') as output:
        json.dump(dict(ImageSha256=identity, Cases=cases, PathMoves=moves), output, indent=2)
    print(f'{len(cases)} unchanged ZM path-offset cases written to {sys.argv[1]}')


if __name__ == '__main__':
    main()
