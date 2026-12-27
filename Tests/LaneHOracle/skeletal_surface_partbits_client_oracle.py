"""Execute unchanged paired-client R_GetPartBitsForSurfaceAndBoneIndex.

Authenticates the MSB-first authored surface mask and model-bone translation.
This is topology evidence, not skeletal rendering or destructible acceptance.
"""
import hashlib
import json
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP

PIN = '7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752'
with open(T6MP, 'rb') as image:
    assert hashlib.sha256(image.read()).hexdigest() == PIN
t = T6mpImage()
surface = t.alloc(80)
output = t.alloc(20)
patterns = [
    [0, 0, 0, 0, 0],
    [0xffffffff] * 5,
    [0x80000000, 1, 0x80000001, 0x55555555, 0xaaaaaaaa],
    [0x12345678, 0x9abcdef0, 0x13579bdf, 0x2468ace0, 0x87654321],
]
patterns += [[(0x80000000 >> (bone & 31)) if word == bone >> 5 else 0
              for word in range(5)] for bone in (0, 1, 30, 31, 32, 63, 64, 95, 96, 127, 128, 159)]
cases = []
for offset in range(160):
    for words in patterns:
        for index, word in enumerate(words):
            t.w32(surface + 48 + index * 4, word)
        t.write(output, bytes([0xcd]) * 20)
        # Actual register ABI: boneIndex EAX, destination EDX, XSurface stack arg.
        t.call(0x75f190, [surface], regs={'eax': offset, 'edx': output})
        observed = t.rbits(output, 5)
        bits = sum(word << ((4 - index) * 32) for index, word in enumerate(words))
        translated = bits >> offset
        expected = [(translated >> ((4 - index) * 32)) & 0xffffffff for index in range(5)]
        assert observed == expected, (offset, words, observed, expected)
        cases.append({'boneOffset': offset, 'surfaceWords': words, 'outputWords': observed})
obj, bones, base, info, lists, buffer, skinned = (t.alloc(n) for n in (0x100, 160 * 32, 160 * 32, 24, 36, 256, 4))
t.w32(obj + 0x54, bones)
t.w32(info, base)
for bone in range(160):
    for matrices in (bones, base):
        t.wf(matrices + bone * 32, 0, 0, 0, 1, 0, 0, 0, 2)
rigid_cases = []
for offset in (0, 1, 31, 32, 128):
    t.write(info + 4, bytes([offset]))
    t.write(surface + 1, bytes([3]))
    t.write(surface + 2, bytes(2))
    t.w32(surface + 0x28, lists)
    for i, bone in enumerate((0, 1, 31)):
        t.write(lists + i * 12, struct.pack('<HHHHI', bone * 64, i + 1, i * 7, i + 2, 0))
    for all_visible in (0, 1):
        for words in patterns:
            for index, word in enumerate(words): t.w32(output + index * 4, word)
            t.write(buffer, bytes([0xcd]) * 256)
            t.w32(skinned, 123)
            returned = t.call(0x75ec60, [obj, surface, info, buffer, all_visible, output], regs={'eax': skinned})
            admitted = [i for i, bone in enumerate((0, 1, 31)) if all_visible or
                        (words[(bone + offset) >> 5] & (0x80000000 >> ((bone + offset) & 31)))]
            assert returned == 24 + len(admitted) * 40
            assert t.r32(buffer) == (-16 - len(admitted)) & 0xffffffff
            observed = []
            for index, original in enumerate(admitted):
                record = t.read(buffer + 0x38 + index * 40, 8)
                values = list(struct.unpack('<HHHH', record))
                assert values == [original * 7 * 3, original + 1, original + 2, sum(i + 1 for i in range(original))]
                observed.append(values)
            assert t.r32(skinned) == 123  # rigid admission never fabricates weighted vertices
            rigid_cases.append({'boneOffset': offset, 'allPartsVisible': bool(all_visible),
                                'visibleWords': words, 'admittedLists': admitted, 'rangeRecords': observed})
weighted_cases = []
t.write(surface + 2, bytes([0x80, 0]))
t.write(surface + 4, struct.pack('<H', 37))
for all_visible in (0, 1):
    t.w32(skinned, 123)
    t.write(buffer, bytes([0xcd]) * 256)
    returned = t.call(0x75ec60, [obj, surface, info, buffer, all_visible, output], regs={'eax': skinned})
    assert returned == 24 and t.r32(skinned) == 160 and t.r32(buffer) == 123
    weighted_cases.append({'allPartsVisible': bool(all_visible), 'vertexCount': 37, 'retainedVertices': 37})
destination = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
    os.path.dirname(__file__), 'Data', 'skeletal_surface_partbits_client.json')
os.makedirs(os.path.dirname(os.path.abspath(destination)), exist_ok=True)
with open(destination, 'w', encoding='utf-8') as stream:
    json.dump({'sha256': PIN, 'function': '0075f190', 'cases': cases,
               'preSkinFunction': '0075ec60', 'rigidCases': rigid_cases, 'weightedCases': weighted_cases}, stream, indent=2)
print(f'PASS: {len(cases)} original client mask translations, {len(rigid_cases)} rigid admission/ranges, '
      f'{len(weighted_cases)} whole weighted surfaces; {destination}')
