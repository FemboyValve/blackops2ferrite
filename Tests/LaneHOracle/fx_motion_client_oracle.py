"""Native FX_GetOrientation fixtures: unchanged t6mp 0040f660 and helpers.

This proves frame construction only, not whole FX renderer acceptance.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
definition, original, current, result = t.alloc(292), t.alloc(28), t.alloc(28), t.alloc(48)
t.wf(original, 0, 0, 0, 1, 10, 20, 30)
t.wf(current, 0, 0, 0, 1, 100, 200, 300)
t.wf(definition + 0x38, 1, 0, 2, 0, 3, 0)
fixtures = {
    0: [0, 0, 0], 0x40: [0x41200000, 0x41a00000, 0x41f00000],
    0x80: [0x42c80000, 0x43480000, 0x43960000],
    0xc0: [0x41300000, 0x41b00000, 0x42040000],
    0x100: [0x42ca0000, 0x434a0000, 0x43978000],
}
for flags, expected_origin in fixtures.items():
    t.w32(definition, flags)
    t.call(0x40f660, [definition, original, current, 0, result])
    actual = t.rbits(result, 12)
    expected_axis = [0x3f800000, 0, 0, 0, 0x3f800000, 0, 0, 0, 0x3f800000] if flags < 0xc0 else [0x3f800000, 0, 0, 0, 0, 0xbf800000, 0x80000000, 0x3f800000, 0]
    assert actual == expected_origin + expected_axis, (flags, actual)
    print(hex(flags), [hex(x) for x in actual], 'PASS')
