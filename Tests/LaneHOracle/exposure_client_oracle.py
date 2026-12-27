"""Original retail client exposure volume selection, adaptation and HDR arithmetic.

All selector/update/initialization/SetExposure routines and CRT pow execute
unchanged. The HDRControl check executes only its authenticated constant prefix
up to 0072b94f, before unrelated water dvar reads. This is numeric owner evidence,
not live renderer or gameplay acceptance.
"""
import math
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP, UC_X86_REG_ESI, UC_X86_REG_EDI

f32 = lambda value: struct.unpack('<f', struct.pack('<f', value))[0]
bits = lambda value: struct.unpack('<I', struct.pack('<f', value))[0]
t = T6mpImage()
world, volumes, planes = t.alloc(0x200), t.alloc(24 * 4), t.alloc(16 * 16)
position, feather, refdef = t.alloc(12), t.alloc(4), t.alloc(0x17100)
view, post, shader_input = t.alloc(0xa00), t.alloc(0xe20), t.alloc(0xe44)
t.w32(0x35cf280, world)
t.w32(world + 0x128, volumes)
t.w32(world + 0x130, planes)
t.w32(view + 0x77c, post)
t.w32(0x34557d4, 0)  # no exposure tweak owner
t.w32(0x34557d8, 0)  # original setter explicitly permits absent dvar
assert t.rf(0xc31160)[0] == 50 and t.rf(0xc3a6ec)[0] == 15
assert t.rf(0xc4bae0)[0] == 20 and t.rf(0xd2b368)[0] == 1


def volume(index, first_plane, plane_count, exposure, increase=1, decrease=1,
           feather_range=0, feather_adjust=0):
    t.w32(volumes + index * 24, (first_plane << 16) | ((plane_count - 1) << 8))
    t.wf(volumes + index * 24 + 4, exposure, increase, decrease,
         feather_range, feather_adjust)


def select(count, coordinates=(0, 0, 0), initial=50):
    t.w32(world + 0x124, count)
    t.wf(position, *coordinates)
    t.wf(feather, initial)
    result = t.call(0x728bc0, [position], regs={'eax': feather})
    return (-1 if result == 0xffffffff else result), t.rf(feather)[0]


# No-volume return leaves in/out feather untouched.
assert select(0, initial=17) == (-1, 17)
# Plane count is the encoded byte PLUS ONE; index is the high16 bits.
volume(0, 3, 2, 2)
t.wf(planes + 3 * 16, 1, 0, 0, -2)
t.wf(planes + 4 * 16, 0, 1, 0, -3)
assert select(1) == (0, -3)
assert select(1, (2, 3, 0)) == (0, 0)  # boundary is inside
assert select(1, (2.01, 0, 0)) == (-1, 50)
# Earlier rejected volumes still contribute to the minimum. First accepted
# volume wins, and later accepted candidates are never visited.
volume(0, 0, 2, 8)
volume(1, 2, 1, 3)
volume(2, 3, 1, 9)
t.wf(planes, 0, 0, 0, -7)
t.wf(planes + 16, 0, 0, 0, 1)
t.wf(planes + 32, 0, 0, 0, -2)
t.wf(planes + 48, 0, 0, 0, -99)
assert select(3) == (1, -7)
print('original00728bc0 empty/boundary/count/index/first-match/cross-volume feather PASS')


def update(old, target_default, count=0, teleported=False):
    t.w32(world + 0x124, count)
    t.wf(world + 0xb8, target_default)
    t.wf(refdef + 0x34, 0, 0, 0)
    t.wf(refdef + 0x16d98, old)
    t.w32(refdef + 0x16d84, int(teleported))
    t.call(0x728ca0, regs={'esi': refdef})
    return t.rf(refdef + 0x16d98, 2)


for old, target, rate in [(5, 2, 15), (2, 5, 20), (2, 2, 20), (-3, -5, 15)]:
    expected = f32(f32(f32(f32(rate - 1) * old) + target) / rate)
    result, linear = update(old, target)
    assert bits(result) == bits(expected)
    assert bits(linear) == bits(f32(math.pow(2, -expected)))
    print('original00728ca0 default', old, target, 'exposure/linear bits',
          '%08x %08x' % (bits(result), bits(linear)), 'PASS')
assert update(10, -2, teleported=True) == [-2, 4]

# With feather=-2, range=.25 and adjust=4, target is 3+4*(-.5)=1.
# Scale below1 clamps adaptation rate, and teleport snaps to authored target.
volume(0, 0, 1, 3, .01, .01, .25, 4)
t.wf(planes, 0, 0, 0, -2)
assert update(10, 99, 1) == [1, .5]
assert update(-10, 99, 1, True) == [1, .5]
# Positive featherRange*negative feather is NOT floored at0.
# Negative range gives positive feather product, upper-clamped at1.
volume(0, 0, 1, 3, 2, 3, -2, 4)
result, linear = update(10, 99, 1)
expected = f32(f32(f32(29 * 10) + 7) / 30)
assert bits(result) == bits(expected)
assert bits(linear) == bits(f32(math.pow(2, -expected)))
print('original00728ca0 volume feather/upper clamp/rate floor/teleport',
      '%08x %08x' % (bits(result), bits(linear)), 'PASS')

# Adaptation is retained frame state: it must not initialize every update or
# insert a time-scaled exponential. Alternate targets and directions repeatedly.
retained = f32(3.25)
for frame in range(120):
    target = f32(-1.125 if frame < 60 else 4.375)
    rate = 20 if retained <= target else 15
    expected = f32(f32(f32(f32(rate - 1) * retained) + target) / rate)
    retained, linear = update(retained, target)
    assert bits(retained) == bits(expected)
    assert bits(linear) == bits(f32(math.pow(2, -expected)))
print('original00728ca0 120 retained frames both adaptation directions',
      '%08x %08x' % (bits(retained), bits(linear)), 'PASS')

# Nontrivial normals/origin authenticate float operation ordering and use of the
# actual view origin, rather than an actor origin or pre-normalized plane.
volume(0, 2, 2, 3)
t.wf(planes + 32, .125, -.25, .5, -.75)
t.wf(planes + 48, 0, 0, -1, 0)
assert select(1, (2, 4, 1)) == (0, -1)
assert select(1, (2, 4, 8)) == (-1, 50)
print('original00728bc0 actual origin/non-axis plane order PASS')

# Restore the authored volume used by the following initialization fixture.
volume(0, 0, 1, 3, 2, 3, -2, 4)
t.wf(planes, 0, 0, 0, -2)
t.w32(world + 0x124, 1)

# Initialization takes raw volume exposure, ignoring feather range/adjust.
t.call(0x728f10, [refdef])
assert t.rf(refdef + 0x16d98)[0] == 3
t.w32(world + 0x124, 0)
t.wf(world + 0xb8, -1.25)
t.call(0x728f10, [refdef])
assert t.rf(refdef + 0x16d98)[0] == -1.25
print('original00728f10 authored/default initial exposure PASS')

# Complete original SetExposure including unmodified CRT pow and null-safe
# dvar callees; narrowing the pow BEFORE reciprocal is observable.
rounding_differences = 0
for exposure in [-4.125, -1.25, .1, .1234567, 1.5, 2.7182817, 4.25, 7.77]:
    exposure = f32(exposure)
    t.wf(refdef + 0x16d98, exposure)
    t.call(0x728de0, regs={'eax': view, 'esi': refdef})
    expected = f32(1 / f32(math.pow(2, f32(exposure + 2))))
    actual = t.rf(post + 0xdf4)[0]
    assert bits(actual) == bits(expected)
    double_first = f32(1 / math.pow(2, f32(exposure + 2)))
    rounding_differences += bits(actual) != bits(double_first)
    print('original00728de0 exposure', exposure, 'remap bits', '%08x' % bits(actual),
          'double-first bits', '%08x' % bits(double_first), 'PASS')

    # Execute the original HDRControl constant prefix, stopping BEFORE the
    # following unrelated dvar getter. No instruction or call is replaced.
    def stop_prefix(uc, address, size, data):
        if address == 0x72b94f:
            uc.emu_stop()
    hook = t.uc.hook_add(UC_HOOK_CODE, stop_prefix)
    t.uc.reg_write(UC_X86_REG_ESP, 0x20000000 - 0x100)
    t.uc.reg_write(UC_X86_REG_ESI, shader_input)
    t.uc.reg_write(UC_X86_REG_EDI, view)
    t.uc.emu_start(0x72b8d0, 0x72b950, count=100)
    t.uc.hook_del(hook)
    assert t.uc.reg_read(UC_X86_REG_EIP) == 0x72b94f
    inverse = f32(1 / actual)
    assert t.rbits(shader_input + 0x7b0, 4) == [bits(actual), 0, bits(inverse), bits(inverse)]
    assert t.rf(shader_input + 0x7c0, 4) == [1, 0, 0, 0]
assert rounding_differences > 0
print('original0072b8d0 HDR prefix exact123/124 vectors; float-narrow-first distinction PASS')
