"""Unmodified client fog initialization, ordinary frame update and shader constants.

No patches or intercepted calls. Includes original CRT math callees.
Ordinary worldFogFlags0 only; world-volume selection is outside these fixtures.
"""
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
base = 0x360c374
backend = t.alloc(0x474300)
refdef = t.alloc(0x17000)
shader_input = t.alloc(0x1000)
view = t.alloc(16)
fog = backend + 0x4741b4
t.w32(0x343e400, backend)
t.w32(shader_input + 0xe44, backend)
t.wf(view, 0, 0, 20, 1)

t.write(base, bytes([0xa5]) * (0x1e4 * 4))
t.call(0x74b540)
assert t.read(base, 0x1e4 * 4) == bytes(0x1e4 * 4)
print('original fog initialization: all four local owners/settings0/index are zero PASS')

bits = lambda f: struct.unpack('<I', struct.pack('<f', f))[0]
values = [10., .25, .5, .75, .125, .25, 12., 2.,
          .125, .25, .5, 1., 0., 0., 15., 45., .9]
t.call(0x74b580, [0] + [bits(v) for v in values])
t.call(0x74b760, [0, 1, 1000, 250])  # zero current density snaps immediately
t.w32(0x3574be8, 1025)
t.w32(refdef + 0x6c, 9999)  # ordinary domain must ignore this refdef clock
t.call(0x726810, [refdef])
current = base + 0xa0
assert t.rf(current + 8, 4)[:3] == [.5, 1., 1.5]
assert t.rf(current + 8, 4)[3] == t.rf(current + 0x28, 4)[3]
assert t.rf(current + 0x28, 3) == [.25, .5, 1.]
assert t.read(fog, 0x50) == t.read(current, 0x50)
print('original ordinary frame: RGB scale premultiply, alpha replacement, complete backend copy PASS')

# Partial transition preserves current timestamps, normalizes blended direction,
# and uses scene.def.time, even when refdef.time is well past the finish.
previous = bytearray(t.read(base + 0x50, 0x50))
target = bytearray(previous)
struct.pack_into('<2i', target, 0, 1000, 1100)
struct.pack_into('<f', previous, 0x18, 20.)
struct.pack_into('<f', target, 0x18, 40.)
struct.pack_into('<3f', previous, 0x38, 0., 2., 0.)
struct.pack_into('<3f', target, 0x38, 2., 0., 0.)
t.write(base + 0xf0, previous)
t.write(base + 0x140, target)
t.w32(current, 77); t.w32(current + 4, 88)
t.w32(0x3574be8, 1050)
t.call(0x726810, [refdef])
assert t.r32(current) == 77 and t.r32(current + 4) == 88
assert t.rf(current + 0x18)[0] == 30.
direction = t.rf(current + 0x38, 3)
assert abs(direction[0] - 2 ** -.5) < 1e-6 and direction[0] == direction[1] and direction[2] == 0.
print('original ordinary transition: scene clock, timestamp retention, normalized direction PASS')

# R_SetFrameFog consumes exactly this backend, including actual math callees.
t.call(0x76dfc0, [view], regs={'esi': shader_input})
assert t.read(shader_input + 0x310, 16) == t.read(fog + 8, 16)
assert t.read(shader_input + 0x340, 16) == t.read(fog + 0x28, 16)
assert t.rf(shader_input + 0x330, 3) == t.rf(fog + 0x38, 3)
assert t.rf(shader_input + 0x2f8)[0] == 30. * .125
assert t.rf(shader_input + 0x300)[0] > 0
print('original shader constants: fog/sun vectors, density/start, full CRT math PASS')

t.w32(base + 0x1e0, 0)
t.write(fog, bytes([0xa5]) * 0x50)
t.call(0x726810, [refdef])
assert t.read(fog, 0x50) == bytes(0x50)
t.call(0x76dfc0, [view], regs={'esi': shader_input})
assert t.read(shader_input + 0x2f0, 0x20) == bytes(0x20)
assert t.read(shader_input + 0x310, 16) == bytes(16)
print('original index0: disabled backend is zero even during transition; density shader constants zero PASS')

# Self-contained paired managed fixtures. These are backend GfxFog values AFTER
# frame color conversion, not script setter arguments. Offsets follow GfxFog.
for name, density, height_density, start_angle, end_angle in [
        ('density_zero', 0., .25, 15., 45.),
        ('height_positive', .125, .25, 15., 45.),
        ('height_negative', .125, -.25, 15., 45.),
        ('angles_equal', .125, .25, 15., 15.)]:
    record = bytearray(0x50)
    struct.pack_into('<4f', record, 8, .5, 1., 1.5, .9)
    struct.pack_into('<4f', record, 0x18, 30., density, height_density, 12.)
    struct.pack_into('<4f', record, 0x28, .25, .5, 1., .9)
    struct.pack_into('<3f', record, 0x38, 1., 0., 0.)
    struct.pack_into('<3f', record, 0x44, start_angle, end_angle, 12.5)
    t.write(fog, record)
    t.write(shader_input, bytes([0xa5]) * 0xe44)
    t.call(0x76dfc0, [view], regs={'esi': shader_input})
    # T6ClientFog.Constants positional order: FogColor, FogConsts, FogConsts2,
    # SunFogDirection, SunFogColor, SunFog.
    expected = [word for at in [0x310, 0x2f0, 0x300, 0x330, 0x340, 0x320]
                for word in t.rbits(shader_input + at, 4)]
    print(name + ': ' + ' '.join('%08x' % word for word in expected))
