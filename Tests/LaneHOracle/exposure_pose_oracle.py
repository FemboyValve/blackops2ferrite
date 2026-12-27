"""Retail exposure of a loaded map at a fixed pose: the first sample the view publishes (G-B2a).

Input: the JSON the hud suite client-render-exposure writes with T6_EXPOSURE_POSE_DUMP=<file> (the captured world's
initWorldSun[0].exposure, exposure volumes and planes, and the eye, all as float bits). The unchanged client routines run
in the isolated client-image harness (unicorn, nothing launched): R_InitModifierVolumes 00728f10 at the eye (the
lifecycle boundary), R_UpdateExposureValue 00728ca0 with refdef.playerTeleported = 1 (the spawn frame), R_SetExposure
00728de0 with no r_exposureTweak / r_exposureValue dvar (null-safe in retail; the managed owner reads them the same
way). These are the t6mp counterparts of t6zm 0088de70 / 0088db60 / 0088dca0 (docs/T6FxViewExposureResearch.md).

Output: exposure, linearExposure and postFxInfo.exposureRemap bits, which the suite asserts.
usage: python -I exposure_pose_oracle.py <dump.json> [...]   (recorded inputs: Data/exposure_pose_mp_raid.json, Data/exposure_pose_zm_transit.json)
"""
import json
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

bits = lambda value: struct.unpack('<I', struct.pack('<f', value))[0]


def run(dump):
    t = T6mpImage()
    volumes, planes = dump['volumes'], dump['planes']
    world = t.alloc(0x200)
    volume_table = t.alloc(max(24 * len(volumes), 16))
    plane_table = t.alloc(max(16 * len(planes), 16))
    refdef, view, post = t.alloc(0x17100), t.alloc(0xa00), t.alloc(0xe20)
    t.w32(0x35cf280, world)
    t.w32(world + 0xb8, dump['sun'])
    t.w32(world + 0x124, len(volumes))
    t.w32(world + 0x128, volume_table)
    t.w32(world + 0x130, plane_table)
    for i, v in enumerate(volumes):
        for j, word in enumerate(v):
            t.w32(volume_table + i * 24 + j * 4, word)
    for i, p in enumerate(planes):
        for j, word in enumerate(p):
            t.w32(plane_table + i * 16 + j * 4, word)
    t.w32(view + 0x77c, post)
    t.w32(0x34557d4, 0)  # r_exposureTweak: null
    t.w32(0x34557d8, 0)  # r_exposureValue: null (the original setter permits it)
    for j, word in enumerate(dump['eye']):
        t.w32(refdef + 0x34 + j * 4, word)
    t.call(0x728f10, [refdef])
    initial = t.rf(refdef + 0x16d98)[0]
    t.w32(refdef + 0x16d84, 1)
    t.call(0x728ca0, regs={'esi': refdef})
    exposure, linear = t.rf(refdef + 0x16d98, 2)
    t.call(0x728de0, regs={'eax': view, 'esi': refdef})
    remap = t.rf(post + 0xdf4)[0]
    print('%s: volumes %d planes %d initial %r exposure %08x linear %08x remap %08x (exposure %r remap %r)' % (
        dump['world'], len(volumes), len(planes), initial, bits(exposure), bits(linear), bits(remap), exposure, remap))


for path in sys.argv[1:]:
    with open(path, encoding='utf-8') as handle:
        run(json.load(handle))
