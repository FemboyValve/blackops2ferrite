# The retail client image (t6mp.exe, unwrapped) as the emulator maps it: the PE's memory image with every import
# address table slot pointing at a unique fake address (IMPORTS: fake address -> import name) so a call through the IAT
# lands on an address the emulator recognises.
import os
import struct

import pefile

BASE = 0x400000
IMPBASE = 0x7fe00000
# t6mp code: .text (00401000..00b54240), .conceal and .interpr (00b55000..00b6f62c)
CODE_BEGIN, CODE_END = 0x401000, 0xb6f62c

IMG = None
IMPORTS = {}


def load(path):
    global IMG
    if IMG is not None:
        return
    pe = pefile.PE(path, fast_load=True)
    if pe.OPTIONAL_HEADER.ImageBase != BASE:
        raise SystemExit('%s: unexpected image base %#x' % (path, pe.OPTIONAL_HEADER.ImageBase))
    pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY['IMAGE_DIRECTORY_ENTRY_IMPORT']])
    img = bytearray(pe.get_memory_mapped_image())
    k = 0
    for entry in pe.DIRECTORY_ENTRY_IMPORT:
        for imp in entry.imports:
            fake = IMPBASE + k * 16
            k += 1
            IMPORTS[fake] = (imp.name or b'ord%d' % imp.ordinal).decode()
            struct.pack_into('<I', img, imp.address - BASE, fake)
    IMG = bytes(img)


def load_default():
    load(os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))


def cstr(rd, a, limit=0x1000):
    """The NUL-terminated byte string at a (rd(address, n) reads memory); None for a NULL pointer."""
    if a == 0:
        return None
    out = b''
    while len(out) < limit:
        c = rd(a, 1)
        if c == b'\0':
            return out
        out += c
        a += 1
    return out


def image_cstr(a, limit=0x400):
    o = a - BASE
    if not (0 <= o < len(IMG)):
        return None
    e = IMG.find(b'\0', o, o + limit)
    return IMG[o:e] if e >= 0 else None
