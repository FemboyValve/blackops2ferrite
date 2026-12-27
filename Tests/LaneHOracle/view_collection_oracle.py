"""Retail T6View code constants (G-B2b): the per-view sky / HDR constants the client view collection publishes.

The unchanged t6mp client routines run in the isolated client-image harness (unicorn, nothing launched):
  R_SetSkyColorMatrix      t6mp 0072b7e0 (t6zm 00890750): colorTempMatrix(r_skyColorTemp) transposed -> consts 0x22..0x24
  R_SetSkyDynamicIntensity t6mp 0072cd60 (t6zm 00891e70): viewParms.axis[0].z against r_sky_intensity_angle0/1,
                           factor0/1 -> consts 0xca (SKY_COLOR_MULTIPLIER, all four lanes)
  R_SetHDRControlConstants t6mp 0072b8d0 (t6zm 00890870): postFxInfo->exposureRemap -> consts 0x7b (hdrControl0)
  R_SetHeroLighting        t6mp 0072b5a0 (t6zm 00890540): colorTempMatrix(6500) * diag(r_heroLightScale) columns
                           -> consts 0x97..0x99 (heroLightingR/G/B; G-B2c, the cloth program)
R_SetSkyConstants (t6zm 008903d0) is inlined in t6mp R_SetupRenderScene at 0072e2a9 (four dvar reads, no arithmetic
beyond int -> float), so it has no callable twin; the suite checks it against the dvars directly.

Output: one line per case with the constant bits the suite (client-view-collection) asserts.
usage: python -I view_collection_oracle.py
"""
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

bits = lambda value: struct.unpack('<I', struct.pack('<f', value))[0]
DVAR_FLOAT = 2
R_SKY_COLOR_TEMP = 0x3455a74
R_SKY_ANGLE0, R_SKY_ANGLE1, R_SKY_FACTOR0, R_SKY_FACTOR1 = 0x3455b6c, 0x3455870, 0x345595c, 0x3455910
R_SKY_DEBUG = 0x3455650
R_HERO_LIGHT_SCALE = 0x3455b3c
DVAR_FLOAT_3 = 4


def color_matrix(t, temp):
    t.reset_heap()
    t.w32(R_SKY_COLOR_TEMP, t.fake_dvar(DVAR_FLOAT, temp))
    consts = t.alloc(0x1000)
    t.call(0x72b7e0, regs={'esi': consts})
    return t.rbits(consts + 0x220, 12)


def sky_intensity(t, forward_z, angle0, angle1, factor0, factor1):
    t.reset_heap()
    for address, value in ((R_SKY_ANGLE0, angle0), (R_SKY_ANGLE1, angle1), (R_SKY_FACTOR0, factor0),
                           (R_SKY_FACTOR1, factor1)):
        t.w32(address, t.fake_dvar(DVAR_FLOAT, value))
    t.w32(R_SKY_DEBUG, 0)  # r_sky_intensity_showDebugDisplay: Dvar_GetBool(null) is false
    axis = t.alloc(0x30)
    t.wf(axis, 0.0, 0.0, forward_z)
    consts = t.alloc(0x1000)
    t.call(0x72cd60, [consts], regs={'eax': axis})
    return t.rbits(consts + 0xca0, 4)


def hdr_control(t, remap_bits):
    t.reset_heap()
    view, post, consts, refdef = t.alloc(0xa00), t.alloc(0xe20), t.alloc(0x1000), t.alloc(0x17100)
    t.w32(view + 0x77c, post)
    t.w32(post + 0xdf4, remap_bits)
    t.call(0x72b8d0, [refdef], regs={'edi': view, 'esi': consts})
    return t.rbits(consts + 0x7b0, 4)


def hero_lighting(t, scale):
    """scale None: r_heroLightScale not registered (Dvar_GetVec3(NULL) is the origin)."""
    t.reset_heap()
    t.w32(R_HERO_LIGHT_SCALE, 0 if scale is None else t.fake_dvar(DVAR_FLOAT_3, *scale))
    view, consts = t.alloc(0xa00), t.alloc(0x1000)
    t.wf(view + 0x774, 1.0, 1.0)  # charPrimaryLightScale diffuse / specular (consts 0x9a, not a T6View parameter)
    t.call(0x72b5a0, regs={'edi': view, 'esi': consts})
    return t.rbits(consts + 0x970, 12)


t = T6mpImage()
for temp in (6500.0, 1650.0, 2222.0, 3000.0, 4000.0, 5000.0, 9000.0, 25000.0):
    print('colorMatrix %r: %s' % (temp, ' '.join('%08x' % b for b in color_matrix(t, temp))))
for case in ((0.0, 90.0, 90.0, 1.0, 1.0), (0.5, 0.0, 60.0, 0.5, 2.0), (-0.25, 0.0, 60.0, 0.5, 2.0),
             (1.0, 0.0, 60.0, 0.5, 2.0), (0.70710677, -30.0, 75.0, 3.0, 0.25), (0.3, 20.0, 20.0, 4.0, 8.0)):
    print('skyIntensity z=%r a0=%r a1=%r f0=%r f1=%r: %s' % (case + (' '.join('%08x' % b for b in sky_intensity(t, *case)),)))
for remap in (0x3d000000, 0x3d3504f3, 0x3e6b011a):
    print('hdrControl0 %08x: %s' % (remap, ' '.join('%08x' % b for b in hdr_control(t, remap))))
for scale in ((1.0, 1.0, 1.0), (0.5, 1.25, 2.0), (0.0, 0.0, 0.0), None):
    print('heroLighting %r: %s' % (scale, ' '.join('%08x' % b for b in hero_lighting(t, scale))))
