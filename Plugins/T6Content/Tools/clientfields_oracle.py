#!/usr/bin/env python3
"""
Oracle for lane G4 / client fields (Docs/T6HudPort.md "Client fields"): runs t6mp's own client-field system in unicorn
on the server game's bgs (level_bgs 0234b770, pClientFields 023498a8): BG_InitClientFields 00616fb0, the registration
(BG_RegisterClientFieldInternal 0054b4a0), BG_FinalizeClientFieldRegistration 00432060 (remove obsolete 006ae810, sort
00424d90, bit allocation 005218e0, hash 00690140), the value accessors (4f5cb0 / 4840e0 set, 44e3b0 / 642d20 get) and the
script builtins (0x858400 .. 0x858a60), and prints what each leaves behind. `BlackOps2CSharpTests hud <install>
clientfields` replays the same scenario through the port (Server/GClientFieldsOracle.g.cs is the --emit-cs output) and
compares line by line.

Memory model: the thread-local block (fs:[0x2c] -> tls[tlsIndex 0343aa74] -> block, block + 0x1a50 = bgs), bgs + 4 =
pClientFields (zeroed 0x1ea0 bytes + the 0x1804-byte callback array pointer left NULL: the server never allocates it),
bgs + 0x12fc4 / 0x12fc8 / 0x12fcc = the level_bgs API (G_InitGame 006a233d: 0042e800 returns 0, 00684540 returns 1).
Hunk_AllocAlignInternal (0053d970) is a bump allocator; Com_Error (004ecfd0) stops the call and records the text.

Usage: python Tools/clientfields_oracle.py [--t6mp PATH] [--list] [--emit-cs PATH]
"""
import argparse
import hashlib
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_builtins_oracle as o  # noqa: E402
import gsc_strings_oracle as base  # noqa: E402
from unicorn.x86_const import UC_X86_REG_FP0, UC_X86_REG_FPSW  # noqa: E402

TLS_INDEX_ADDR = 0x343aa74
BGS = 0x234b770
CLIENT_FIELDS = 0x23498a8
HUNK_ALLOC = 0x53d970
COM_ERROR = 0x4ecfd0
INIT = 0x616fb0
REGISTER = 0x54b4a0
FINALIZE = 0x432060
SET_INT, SET_FLOAT, GET_INT, GET_FLOAT = 0x4f5cb0, 0x4840e0, 0x44e3b0, 0x642d20
GET_FIELD = 0x4c4b30
GET_VERSION = 0x54d240
SET_FROM_NAME = 0x662370
SET_NAME = 0x685360
MATCH_STATE = 0x2369b00
HUNK = base.HEAP + 0x300000
DATA = base.SCRATCH + 0x50000            # scratch data blob for the accessors


def u32(v):
    return struct.pack('<I', v & 0xffffffff)


class CfOracle(o.Oracle):
    def __init__(self):
        super().__init__()
        m = self.m
        uc = m.uc
        self.error = None
        # TLS: teb + 0x2c -> tls array; tls[0] -> block; block + 0x1a50 -> bgs
        tls = m.alloc(0x40)
        block = m.alloc(0x2000)
        uc.mem_write(tls, bytes(0x40))
        uc.mem_write(block, bytes(0x2000))
        uc.mem_write(0x7ff00000 + 0x2c, u32(tls))
        uc.mem_write(TLS_INDEX_ADDR, u32(0))
        uc.mem_write(tls, u32(block))
        uc.mem_write(block + 0x1a50, u32(BGS))
        uc.mem_write(BGS + 4, u32(CLIENT_FIELDS))
        uc.mem_write(BGS + 0x12fc0, u32(0))
        uc.mem_write(BGS + 0x12fc4, u32(0x42e800))
        uc.mem_write(BGS + 0x12fc8, u32(0x684540))
        uc.mem_write(BGS + 0x12fcc, u32(0x684540))
        uc.mem_write(CLIENT_FIELDS, bytes(0x1ea0))
        self.hunk = HUNK
        self.com_error = None
        uc.hook_add(o.UC_HOOK_CODE, self._hunk, begin=HUNK_ALLOC, end=HUNK_ALLOC)
        uc.hook_add(o.UC_HOOK_CODE, self._com_error, begin=COM_ERROR, end=COM_ERROR)

    def _hunk(self, uc, address, size, user):
        esp = uc.reg_read(o.UC_X86_REG_ESP)
        ret, n = struct.unpack('<II', uc.mem_read(esp, 8))
        a = (self.hunk + 31) & ~31
        uc.mem_write(a, bytes(n))
        self.hunk = a + n
        uc.reg_write(o.UC_X86_REG_EAX, a)
        uc.reg_write(o.UC_X86_REG_ESP, esp + 4)
        uc.reg_write(o.UC_X86_REG_EIP, ret)

    def _com_error(self, uc, address, size, user):
        esp = uc.reg_read(o.UC_X86_REG_ESP)
        ret, code, fmt = struct.unpack('<III', uc.mem_read(esp, 12))
        text = o.printf_subset(t6mp_image.image_cstr(fmt).decode('latin1'), uc, esp + 12)
        self.com_error = text
        uc.emu_stop()

    def call(self, fn, args=(), **regs):
        self.com_error = None
        r = self.m.call(fn, args, **regs)
        return r

    # ---- dumps ----
    def dump(self):
        m = self.m
        out = []
        base_ = CLIENT_FIELDS
        out.append('registered:%d hash:%08x highest:%d' % (m.u32(base_), m.u32(base_ + 0x1e94), m.u32(base_ + 0x1e98)))
        for s in range(12):
            sb = base_ + 4 + s * 0x28c
            n = m.u32(sb)
            words = m.u32(sb + 0x284)
            wp = m.u32(sb + 0x288)
            wl = ['%x/%x' % (m.u32(wp + i * 8 + 4), m.u32(wp + i * 8)) for i in range(words)]
            line = 'set%d fields=%d words=%d [%s]' % (s, n, words, ' '.join(wl))
            out.append(line)
            for i in range(n):
                f = m.u32(sb + 4 + i * 4)
                name = self.name_of(m.u32(f + 0xc) & 0xffff)
                out.append('  %s ver=%d type=%d bits=%d bitOfs=%d off=%x mask=%08x obs=%d min=%08x max=%08x' % (
                    name, m.u32(f + 0x34), m.u32(f + 0x14), m.u32(f + 0x30), m.u32(f + 0x2c) & 0xff, m.u32(f + 0x10),
                    m.u32(f + 0x20), (m.u32(f + 0x2c) >> 8) & 0xff, m.u32(f + 0x18), m.u32(f + 0x1c)))
        return out

    def name_of(self, sid):
        if sid == 0:
            return '(null)'
        a = 0x2c22f80 + sid * 0x18 + 4 if False else None
        mt = self.m.u32(0x2c22aa4)
        return bytes(self.m.uc.mem_read(mt + sid * 0x18 + 4, 0x40)).split(b'\0')[0].decode('latin1')


F = lambda x: struct.unpack('<I', struct.pack('<f', x))[0]
NAME = base.SCRATCH + 0x61000


class Replay(CfOracle):
    """The scenario machine: every step is one text line in, one text line out (the C# suite replays the same text)."""

    def cstr(self, text):
        self.m.uc.mem_write(NAME, text.encode('latin1') + b'\0')
        return NAME

    def step(self, line):
        t = line.split(' ')
        op = t[0]
        m = self.m
        if op == 'init':
            self.call(INIT)
            return 'ok'
        if op == 'reg':       # reg <system> <name> <version> <bits> <type> <minbits> <maxbits>
            system, name, ver, bits, typ = int(t[1]), t[2], int(t[3]), int(t[4]), int(t[5])
            mn, mx = int(t[6], 16), int(t[7], 16)
            ptr = self.cstr(name)
            if typ == 1:
                r = self.call(0x6b2ef0, (system, ptr, ver, bits, typ, mn, mx, 0, 0, 0))
            else:
                r = self.call(REGISTER, (system, ptr, ver, bits, typ, 0, 0, 0))
            if self.com_error:
                return 'error:' + self.com_error
            return 'ok' if r else 'null'
        if op == 'fin':
            self.call(FINALIZE)
            return ('error:' + self.com_error) if self.com_error else 'ok'
        if op == 'dump':
            return '|'.join(self.dump())
        if op in ('seti', 'setf', 'geti', 'getf'):   # <op> <system> <name> <word hex> [value]
            system, name, word = int(t[1]), t[2], int(t[3], 16)
            ptr = self.cstr(name)
            fld = self.call(GET_FIELD, (system, ptr, 1))
            if not fld:
                return 'nofield'
            off = m.u32(fld + 0x10)
            m.uc.mem_write(DATA, bytes(0x600))
            m.uc.mem_write(DATA + off, u32(word))
            if op == 'seti':
                self.call(SET_INT, (system, fld, DATA, int(t[4])))
            elif op == 'setf':
                self.call(SET_FLOAT, (system, fld, DATA, int(t[4], 16)))
            elif op == 'geti':
                return 'int:%08x' % (self.call(GET_INT, (system, ptr, DATA)) & 0xffffffff)
            else:
                self.call(GET_FLOAT, (system, ptr, DATA))
                top = (m.uc.reg_read(UC_X86_REG_FPSW) >> 11) & 7
                return 'float:%08x' % to_f32(m.uc.reg_read(UC_X86_REG_FP0 + top))
            return 'word:%08x' % m.u32(DATA + off)
        if op == 'ver':       # ver <setname> <fieldname>
            a = self.cstr(t[1])
            b = NAME + 0x100
            m.uc.mem_write(b, t[2].encode('latin1') + b'\0')
            return 'ver:%d' % (self.call(GET_VERSION, (a, b)) & 0xffffffff)
        raise ValueError(line)


def to_f32(st0):
    """ST0 as unicorn reads it (mantissa, exponent word) -> the bits of the float the caller's fstp dword stores."""
    mant, expw = st0
    sign = -1.0 if expw & 0x8000 else 1.0
    e = expw & 0x7fff
    if e == 0 and mant == 0:
        return 0
    if e == 0x7fff:
        high = 0x80000000 if expw & 0x8000 else 0
        return (0x7f800000 if mant & 0x7fffffffffffffff == 0 else 0x7fc00000) | high
    value = sign * mant * 2.0 ** (e - 16383 - 63)
    return struct.unpack('<I', struct.pack('<f', value))[0]


def scenarios():
    S = []
    add = S.append
    # registration, finalization, the bit packing and the hash
    add(['init', 'reg 0 alpha 1 4 0 0 0', 'reg 0 beta 1 5 0 0 0', 'reg 0 gamma 2 32 0 0 0',
         'reg 0 ratio 1 9 1 %x %x' % (F(0.0), F(100.0)), 'fin', 'dump'])
    add(['init', 'reg 5 hudcolor 1 3 0 0 0', 'reg 5 Zeta 1 20 0 0 0', 'reg 5 eta 3 12 1 %x %x' % (F(-1.0), F(1.0)),
         'reg 5 theta 1 1 0 0 0', 'reg 5 iota -2 7 0 0 0', 'reg 5 kappa 1 32 0 0 0', 'fin', 'dump'])
    add(['init', 'reg 1 a 1 31 0 0 0', 'reg 1 b 1 2 0 0 0', 'fin', 'dump'])
    add(['init', 'reg 4 pl 1 16 0 0 0', 'reg 4 pl2 1 17 0 0 0', 'fin', 'dump'])
    add(['init', 'reg 3 x 1 1 0 0 0', 'reg 6 x 1 1 0 0 0', 'reg 11 y 1 2 0 0 0', 'fin', 'fin', 'dump'])
    # errors
    add(['init', 'reg 0 dup 1 3 0 0 0', 'reg 0 dup 1 3 0 0 0', 'reg 0 big 1 33 0 0 0', 'reg 0 zero 1 0 0 0 0',
         'reg 0 ok 1 32 0 0 0', 'fin', 'reg 0 late 1 4 0 0 0', 'dump'])
    # versions
    add(['init', 'reg 0 versioned 7 4 0 0 0', 'reg 5 other -9 4 0 0 0', 'ver world versioned', 'ver WORLD versioned',
         'ver toplayer other', 'ver nosuchset x', 'ver world nosuchfield', 'fin', 'dump'])
    # the 160-field limit of a set
    add(['init'] + ['reg 7 f%d 1 1 0 0 0' % i for i in range(162)] + ['fin', 'dump'])
    # values: ints
    steps = ['init', 'reg 0 lo 1 4 0 0 0', 'reg 0 mid 1 5 0 0 0', 'reg 0 top 1 23 0 0 0', 'reg 6 one 1 1 0 0 0',
             'reg 6 wide 1 32 0 0 0', 'reg 6 w2 1 7 0 0 0', 'fin']
    for system, fields, bits in ((0, ('lo', 'mid', 'top'), (4, 5, 23)), (6, ('one', 'wide', 'w2'), (1, 32, 7))):
        for fld, b in zip(fields, bits):
            for word in (0, 0xffffffff, 0xa5a5a5a5):
                for v in (0, 1, 2, 3, 15, 16, 31, 127, 255, (1 << b) if b < 32 else 0x7fffffff,
                          ((1 << b) + 1) if b < 31 else 5, -1, -123456, 0x7fffffff, -0x80000000):
                    steps.append('seti %d %s %08x %d' % (system, fld, word, v))
            for word in (0, 0xffffffff, 0xdeadbeef, 0x80000000, 0x12345678):
                steps.append('geti %d %s %08x' % (system, fld, word))
    add(steps)
    # values: floats
    steps = ['init', 'reg 0 f8 1 8 1 %x %x' % (F(0.0), F(1.0)), 'reg 0 fneg 1 12 1 %x %x' % (F(-50.0), F(50.0)),
             'reg 0 f32 1 32 1 %x %x' % (F(0.0), F(1.0)), 'reg 0 f31 1 31 1 %x %x' % (F(-3.5), F(7.25)),
             'reg 0 f1 1 1 1 %x %x' % (F(2.0), F(4.0)), 'reg 0 f24 1 24 1 %x %x' % (F(0.0), F(16777215.0)),
             'reg 0 fflat 1 4 1 %x %x' % (F(3.0), F(3.0)), 'fin']
    values = [0.0, -0.0, 0.25, 0.5, 0.999, 1.0, 1.5, -1.0, 100.0, -100.0, 3.14159, 7.25, -3.5, 1e9, -1e9, 0.4999999,
              0.5000001, 255.0, 16777215.0, 1e-30, float('nan'), float('inf'), float('-inf'), 49.99, -49.99, 2.9999,
              3.0, 4.0, 1.9999999]
    for fld in ('f8', 'fneg', 'f32', 'f31', 'f1', 'f24', 'fflat'):
        for v in values:
            steps.append('setf 0 %s a5a5a5a5 %x' % (fld, F(v)))
        for word in (0, 1, 0xff, 0x80, 0x7f, 0xfff, 0x800, 0xffffffff, 0x80000000, 0x7fffffff, 0xdeadbeef, 0x12345678):
            steps.append('getf 0 %s %08x' % (fld, word))
    add(steps)
    return S


def run_all():
    orc = Replay()
    out = []
    for sc in scenarios():
        out.append(['%s => %s' % (line, orc.step(line)) for line in sc])
    return out


def cs_literal(s):
    return '"' + s.replace('\\', '\\\\').replace('"', '\\"').replace('\n', '\\n') + '"'


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe'))
    ap.add_argument('--list', action='store_true')
    ap.add_argument('--emit-cs', default=None)
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    result = run_all()
    flat = [l for sc in result for l in sc]
    sha = hashlib.sha1('\n'.join(flat).encode()).hexdigest()
    if a.list:
        print('\n'.join(flat))
    print('%d steps in %d scenarios, sha1 %s' % (len(flat), len(result), sha))
    if a.emit_cs:
        with open(a.emit_cs, 'w', encoding='utf-8', newline='\n') as f:
            f.write('// <auto-generated>\n// Plugins/T6Content/Tools/clientfields_oracle.py --emit-cs: t6mp\'s own client field system run in unicorn.\n// </auto-generated>\n')
            f.write('namespace T6.Game;\n\ninternal static class GClientFieldsOracle\n{\n')
            f.write('    public const string Sha1 = "%s";\n\n' % sha)
            f.write('    /// <summary>Scenarios: each step is "input => expected output" (see Replay.step in the generator).</summary>\n')
            f.write('    public static readonly string[][] Scenarios =\n    [\n')
            for sc in result:
                f.write('        [\n')
                for l in sc:
                    f.write('            %s,\n' % cs_literal(l))
                f.write('        ],\n')
            f.write('    ];\n}\n')


if __name__ == '__main__':
    main()
