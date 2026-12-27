"""Unchanged client0080e1e0 Type7 model draw and real radians/AxisToQuat.

Only final renderer submission is controlled. This proves placement, random
visual selection and renderer flags; mesh/depth/GPU acceptance is separate.
"""
import os, sys, json
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP

t = T6mpImage()
draw, state, elem, definition, effect, samples, models = [t.alloc(n) for n in (128, 128, 64, 300, 512, 96, 12)]
t.w32(draw + 0x28, effect); t.w32(draw + 0x2c, elem); t.w32(draw + 0x30, definition)
t.w32(state + 0x3c, samples)
t.wf(state, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1)
t.wf(state + 0x4c, 1, 2, 3); t.wf(state + 0x64, 1000)
t.wf(state + 0x30, .25, .75)
for lane in range(3):
    t.wf(definition + 0x60 + lane * 8, [.1, -.2, .3][lane], [.4, .5, -.6][lane])
    t.wf(definition + 0x78 + lane * 8, [.001, -.002, .003][lane], [.0004, .0005, -.0006][lane])
for i in range(3): t.w32(models + i * 4, 0x123450 + i * 16)
events = []
def boundary(uc, address, size, _):
    if address != 0x80e38f: return
    sp = uc.reg_read(UC_X86_REG_ESP)
    args = [t.r32(sp + i * 4) for i in range(5)]
    assert args[3] == elem + 0x20 and args[4] == 0x45800000, args
    events.append(dict(model=args[0], flags=args[2], placement=t.rf(args[1], 8)))
    uc.reg_write(UC_X86_REG_EIP, address + 5)
t.uc.hook_add(UC_HOOK_CODE, boundary)
cases = [
    (0, 255, 250, 2, 0, 0, False, 1),
    (31, 32, 100, 2, 0, 0, False, 3),
    (31, 32, 300, 2, 0, 0, False, 3),
    (31, 32, 600, 2, 0, 0, False, 3),
    (200, 0, 300, 2, 0x1000, 0, False, 1),
    (200, 0, 600, 2, 0x21000, 2, True, 3),
    (0, 255, 250, 0, 0, 0, False, 1),
    (0, 255, 250, -2, 0, 0, False, 1),
]
for seed, rest, elapsed, scale, flags, effect_flags, infrared, count in cases:
    events.clear()
    t.w32(state + 0x40, seed); t.w32(state + 0x60, seed)
    t.wf(state + 0x68, elapsed)
    t.wf(state + 0x30, elapsed / 1000, 1 - elapsed / 1000)
    t.wf(samples + 0x14, scale); t.wf(samples + 0x44, scale * 2)
    t.write(elem + 2, bytes([rest])); t.w32(definition, flags)
    t.write(effect + 0xfa, bytes([effect_flags])); t.write(draw + 0x60, bytes([infrared]))
    t.write(definition + 0xb9, bytes([count])); t.w32(definition + 0xc4, 0x123450 if count == 1 else models)
    t.call(0x80e1e0, [draw, state])
    assert len(events) == (0 if scale == 0 else 1), (cases, events)
    if events:
        expected_model = 0x123450 if count == 1 else 0x123450 + ((t.r32(0xc70b20 + (seed + 21) * 4) & 65535) * count >> 16) * 16
        expected_flags = (flags & 0x1000) << 18 | (64 if effect_flags & 2 else 0) | (128 if infrared and flags & 0x20000 else 0)
        assert events[0]['model'] == expected_model and events[0]['flags'] == expected_flags, events
        assert events[0]['placement'][4:7] == [1, 2, 3]
        assert abs(events[0]['placement'][7] - scale * (1 + elapsed / 1000)) < 1e-6
    print(json.dumps(dict(seed=seed, rest=rest, elapsed=elapsed, baseScale=scale, definitionFlags=flags,
                         effectFlags=effect_flags, infrared=infrared, visualCount=count, result=events)))
print('actual model native fixtures: 8 PASS (unchanged model/radians/quaternion routines)')
