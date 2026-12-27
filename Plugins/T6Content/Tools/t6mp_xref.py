#!/usr/bin/env python3
"""
Cross-reference helper over the decrypted retail client (t6mp.exe) for matching reference functions (server addresses
in the BlackOps2 reconstruction) to their t6mp addresses, as the port contracts require for address banners.

  python Tools/t6mp_xref.py str "<text>"      where the string lives, which instructions push / load its address, and
                                              the start of each containing function
  python Tools/t6mp_xref.py calls <addr>      the direct call targets of the function at addr, in order
  python Tools/t6mp_xref.py callers <addr>    every direct call site of addr and its containing function
  python Tools/t6mp_xref.py dis <addr> [n]    disassembly of the function at addr (up to its int3 padding, or n bytes)

Function starts are found the way MSVC lays t6mp out: the nearest 16-aligned address after int3 / ret padding.
"""
import os
import struct
import sys

import capstone

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402

MD = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)


def img():
    return t6mp_image.IMG, t6mp_image.BASE


def func_start(a):
    image, base = img()
    a &= ~0xf
    while a > t6mp_image.CODE_BEGIN and image[a - base - 1] not in (0xcc, 0xc3, 0xc2):
        a -= 0x10
    return a


def func_bytes(a, limit=0x4000):
    image, base = img()
    o = a - base
    end = image.find(b'\xcc\xcc', o, o + limit)
    return image[o:end if end > 0 else o + limit]


def text():
    image, base = img()
    return image[t6mp_image.CODE_BEGIN - base:t6mp_image.CODE_END - base]


def code_refs(value):
    """Code addresses whose bytes contain the 32-bit little-endian value (push imm / mov / cmp operands)."""
    t, pat, out = text(), struct.pack('<I', value), []
    i = t.find(pat)
    while i >= 0:
        out.append(t6mp_image.CODE_BEGIN + i)
        i = t.find(pat, i + 1)
    return out


def call_sites(target):
    t, out = text(), []
    for i in range(len(t) - 5):
        if t[i] == 0xe8:
            dst = (t6mp_image.CODE_BEGIN + i + 5 + struct.unpack_from('<i', t, i + 1)[0]) & 0xffffffff
            if dst == target:
                out.append(t6mp_image.CODE_BEGIN + i)
    return out


def cmd_str(s):
    image, base = img()
    needle = s.encode('latin1') + b'\0'
    i = image.find(needle)
    while i >= 0:
        if i == 0 or image[i - 1] == 0:
            a = base + i
            print('string %08x %r' % (a, s))
            for r in code_refs(a):
                print('  ref %08x in function %08x' % (r, func_start(r)))
        i = image.find(needle, i + 1)


def cmd_calls(a):
    for ins in MD.disasm(func_bytes(a), a):
        if ins.mnemonic == 'call':
            print('  %08x: call %s' % (ins.address, ins.op_str))


def cmd_callers(a):
    for site in call_sites(a):
        print('  %08x in function %08x' % (site, func_start(site)))


def cmd_dis(a, n=None):
    image, base = img()
    data = func_bytes(a) if n is None else image[a - base:a - base + n]
    for ins in MD.disasm(data, a):
        extra = ''
        for tok in ins.op_str.replace(',', ' ').replace('[', ' ').replace(']', ' ').split():
            if tok.startswith('0x'):
                v = int(tok, 16)
                s = t6mp_image.image_cstr(v) if v >= base else None
                if s and len(s) > 2 and all(32 <= c < 127 for c in s):
                    extra = '   ; "%s"' % s.decode('latin1')
        print('  %08x: %s %s%s' % (ins.address, ins.mnemonic, ins.op_str, extra))


def main():
    t6mp_image.load_default()
    cmd, arg = sys.argv[1], sys.argv[2]
    if cmd == 'str':
        cmd_str(arg)
    elif cmd == 'calls':
        cmd_calls(int(arg, 16))
    elif cmd == 'callers':
        cmd_callers(int(arg, 16))
    elif cmd == 'dis':
        cmd_dis(int(arg, 16), int(sys.argv[3], 16) if len(sys.argv) > 3 else None)
    else:
        raise SystemExit(__doc__)


if __name__ == '__main__':
    main()
