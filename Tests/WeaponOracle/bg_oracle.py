"""Differential oracle for the bg weapon functions: runs the retail dedicated server's routines (unicorn, isolated
functions only, never the game) over a snapshot of the registry's weapon structs.

  python bg_oracle.py <meta.json> <regions.bin> <out.json>

The snapshot is written by `BlackOps2CSharpTests weapons <install> <map> --oracle` (T6WeaponOracle): the WeaponVariantDef /
WeaponDef / WeaponAttachment / WeaponAttachmentUnique structs of every registered weapon relocated to 0x40000000+,
the bg_weaponVariantDefs table and bg_weaponAttachmentDefault written at the server's addresses.
"""
import json
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'GjkOracle'))
from retail_image import RetailImage  # noqa: E402
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EDX  # noqa: E402

meta = json.load(open(sys.argv[1]))
regions = open(sys.argv[2], 'rb').read()
img = RetailImage()
uc = img.uc

# the registry's weapon structs
uc.mem_map(0x40000000, 0x01000000)
count, = struct.unpack_from('<i', regions, 0)
pos = 4
for _ in range(count):
    address, length = struct.unpack_from('<Ii', regions, pos)
    pos += 8
    uc.mem_write(address, regions[pos:pos + length])
    pos += length

TABLE = img.addr('?bg_weaponVariantDefs@@3PAPAUWeaponVariantDef@@A')
DEFAULT_ATTACHMENT = img.addr('?bg_weaponAttachmentDefault@@3PAUWeaponAttachment@@A')
CLIP_DVAR = img.addr('?player_clipSizeMultiplier@@3PBUdvar_t@@B')
for index, address in enumerate(meta['variants']):
    img.w32(TABLE + 4 * index, address)
img.w32(DEFAULT_ATTACHMENT, meta['defaultAttachment'])
# player_clipSizeMultiplier: a float dvar (type 2, current value at +0x18) of 1.0
dvar = img.alloc(0x60)
img.w32(dvar + 0x10, 2)
img.wf(dvar + 0x18, 1.0)
img.w32(CLIP_DVAR, dvar)


def sym(name):
    return img.addr(name)


# (retail address, result: 'i' eax, 'b' al, 'f' xmm0 float bits)
FUNCTIONS = {
    'BG_GetFireTime': (0x00876d80, 'i'), 'BG_GetReloadTime': (0x00876e30, 'i'), 'BG_GetReloadEmptyTime': (0x00876ee0, 'i'),
    'BG_GetReloadAddTime': (0x00876f90, 'i'), 'BG_GetReloadQuickTime': (0x00877040, 'i'),
    'BG_GetReloadQuickEmptyTime': (0x008770f0, 'i'), 'BG_GetReloadQuickAddTime': (0x008771a0, 'i'),
    'BG_GetFireType': (0x00877720, 'i'), 'BG_GetFirstRaiseTime': (0x00877d40, 'i'), 'BG_GetAltDropTime': (0x00877e20, 'i'),
    'BG_GetAltRaiseTime': (0x00877db0, 'i'), 'BG_GetReloadAmmoAdd': (0x00877e90, 'i'), 'BG_GetReloadStartAdd': (0x00877f00, 'i'),
    'BG_GetOverlayReticle': (0x008783e0, 'i'), 'BG_GetAltWeapon': (0x00877250, 'u'), 'BG_GetDualWieldWeapon': (0x008772d0, 'u'),
    'BG_IsDualWield': (0x00875fb0, 'b'), 'BG_IsDualMag': (0x00876070, 'b'), 'BG_IsSharedAmmo': (0x008761c0, 'b'),
    'BG_IsSegmentedReload': (0x00876220, 'b'), 'BG_IsAltWeaponAdsOnly': (0x00877350, 'b'),
    'BG_IsAltWeaponDisableSwitching': (0x008773b0, 'b'), 'BG_GetClipSize': (0x00870210, 'i'),
    'BG_GetDamageRangeScale': (0x00877bd0, 'f'), 'BG_GetADSZoomInFrac': (0x008769d0, 'f'),
}

out = {}
for name, (address, kind) in FUNCTIONS.items():
    rows = []
    for weapon in meta['weapons']:
        eax = img.call(address, [weapon])
        if kind == 'i':
            value = struct.unpack('<i', struct.pack('<I', eax))[0]
        elif kind == 'u':
            value = eax
        elif kind == 'b':
            value = eax & 0xff
        else:
            from unicorn.x86_const import UC_X86_REG_XMM0
            raw = img.uc.reg_read(UC_X86_REG_XMM0)
            value = struct.unpack('<f', struct.pack('<I', raw & 0xffffffff))[0]
        rows.append([weapon, value])
    out[name] = rows
json.dump(out, open(sys.argv[3], 'w'))
print('ok', {k: len(v) for k, v in out.items()})
