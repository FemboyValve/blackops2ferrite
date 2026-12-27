"""Unchanged client UpdateEntTimesForTimeDelta00890960 (EAX entity, EDX delta).

Authenticates four exact fields, zero preservation, eType admission and signed
32-bit wrap. The recovered reading edition names the server body006814b0.
No instruction patches or intercepted calls. Packet copying/codec is not tested.
"""
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
entity = t.alloc(0xf8)
fields = (0x10, 0x34, 0x80, 0x54)
cases = 0
for kind in (0, 1, 2, 4, 0x12, 0x60, 0x61, 0x62):
    for values, delta in (((100, 200, 300, 400), 1500), ((0, 0, 0, 0), 1500),
                          ((100, 0, 300, 400), -50),
                          ((0x7ffffff0, 0xfffffff0, 300, 400), 100)):
        # Non-time bytes must remain exact, not be generically shifted.
        original = bytearray([0xa5] * 0xf8)
        struct.pack_into('<H', original, 0xd8, kind)
        for field, value in zip(fields, values):
            struct.pack_into('<I', original, field, value)
        t.write(entity, original)
        t.call(0x890960, [], regs={'eax': entity, 'edx': delta})
        expected = bytearray(original)
        for index, (field, value) in enumerate(zip(fields, values)):
            if value and (index != 3 or kind in (0, 4, 0x61)):
                struct.pack_into('<I', expected, field, (value + delta) & 0xffffffff)
        assert t.read(entity, 0xf8) == bytes(expected), (kind, values, delta)
        cases += 1
print(f'unchanged archived entity retime: {cases} full-image fields/type/zero/wrap cases PASS')
