#!/usr/bin/env python3
"""
Oracle for lane G4 / hud elems (Docs/T6HudPort.md): runs t6mp's own hud elem field callbacks (GameFields.HudElemFields
setters / getters, cdecl (game_hudelem_s *, index)) and HudElem methods (cdecl (scr_entref_t)) in unicorn on a
hand-built script stack and a hand-built game_hudelem_s, and prints what each leaves behind: the script error text, or
the value pushed, plus the 0x88 bytes of the hud elem afterwards and the client's ps.hudElemLastAssignedSoundID. The C#
suite `BlackOps2CSharpTests hud <install> hudelem` replays the same cases through the port (Server/GHudElemOracle.g.cs
is this script's --emit-cs output) and compares byte for byte.

Memory: g_hudelems 021c5140 (slot 0 is the case's elem), level.time 02367318, level.clients 02366b80 -> a scratch client
array (stride 0x57f8). The FPU is as the process starts it: x87 control word 0x27f (53-bit precision), MXCSR 0x1f80
(gsc_builtins_oracle.py notes the open item about the retail game's precision after the D3D device exists).
Cases that need other game systems (materials, localized strings, entities, configstrings, the gametype list) are not
here; the suite covers those by hand-derived expectations.

Usage: python Tools/hudelem_oracle.py [--t6mp PATH] [--list] [--emit-cs PATH]
"""
import argparse
import hashlib
import os
import re
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_builtins_oracle as o  # noqa: E402
import gsc_strings_oracle as base  # noqa: E402

HUDELEMS = 0x21c5140
HE_SIZE = 0x88
LEVEL_TIME = 0x2367318
LEVEL_CLIENTS = 0x2366b80
CLIENTS = base.SCRATCH + 0x40000            # the scratch client array (2 clients)
CLIENT_SIZE = 0x57f8
SOUND_ID = 0x5c0


def u32(v):
    return struct.pack('<I', v & 0xffffffff)


def base_blob(patches=()):
    """A deterministic hud elem: non-trivial colours, positions, flags and align bits, so every callback has something
    to preserve or overwrite. patches: (offset, struct format, value)."""
    b = bytearray(HE_SIZE)
    struct.pack_into('<f', b, 0x00, 12.5)          # x
    struct.pack_into('<f', b, 0x04, -3.0)          # y
    struct.pack_into('<f', b, 0x08, 7.0)           # z
    struct.pack_into('<f', b, 0x0c, 2.0)           # fontScale
    struct.pack_into('<f', b, 0x10, 1.0)           # fromFontScale
    struct.pack_into('<i', b, 0x14, 3500)          # fontScaleStartTime
    b[0x18:0x1c] = bytes((0x10, 0x20, 0x30, 0x40))  # color
    b[0x1c:0x20] = bytes((0xf0, 0xe0, 0xd0, 0xc0))  # fromColor
    struct.pack_into('<i', b, 0x20, 4000)          # fadeStartTime
    struct.pack_into('<i', b, 0x24, 3600)          # scaleStartTime
    struct.pack_into('<f', b, 0x28, 1.5)           # fromX
    struct.pack_into('<f', b, 0x2c, 2.5)           # fromY
    struct.pack_into('<i', b, 0x30, 3700)          # moveStartTime
    struct.pack_into('<i', b, 0x34, 9000)          # time
    struct.pack_into('<i', b, 0x38, 800)           # duration
    struct.pack_into('<f', b, 0x3c, 4.25)          # value
    struct.pack_into('<f', b, 0x40, 9.0)           # sort
    b[0x44:0x48] = bytes((1, 2, 3, 4))             # glowColor
    struct.pack_into('<i', b, 0x48, 3300)          # fxBirthTime
    struct.pack_into('<I', b, 0x4c, 0x1234)        # flags
    struct.pack_into('<h', b, 0x50, 0x3ff)         # targetEntNum
    struct.pack_into('<h', b, 0x52, 0)             # fontScaleTime
    struct.pack_into('<h', b, 0x54, 0)             # fadeTime
    struct.pack_into('<h', b, 0x56, 17)            # label
    struct.pack_into('<h', b, 0x58, 33)            # width
    struct.pack_into('<h', b, 0x5a, 44)            # height
    struct.pack_into('<h', b, 0x5c, 55)            # fromWidth
    struct.pack_into('<h', b, 0x5e, 66)            # fromHeight
    struct.pack_into('<h', b, 0x60, 77)            # scaleTime
    struct.pack_into('<h', b, 0x62, 88)            # moveTime
    struct.pack_into('<h', b, 0x64, 99)            # text
    struct.pack_into('<h', b, 0x66, 111)           # fxLetterTime
    struct.pack_into('<h', b, 0x68, 122)           # fxDecayStartTime
    struct.pack_into('<h', b, 0x6a, 133)           # fxDecayDuration
    struct.pack_into('<h', b, 0x6c, 144)           # fxRedactDecayStartTime
    struct.pack_into('<h', b, 0x6e, 155)           # fxRedactDecayDuration
    b[0x70] = 1                                    # type
    b[0x71] = 3                                    # font
    b[0x72] = 0x06                                 # alignOrg
    b[0x73] = 0xa2                                 # alignScreen
    b[0x74] = 5                                    # materialIndex
    b[0x75] = 6                                    # offscreenMaterialIdx
    b[0x76] = 0x04                                 # fromAlignOrg
    b[0x77] = 0x31                                 # fromAlignScreen
    b[0x78] = 9                                    # soundID
    b[0x79] = 7                                    # ui3dWindow
    struct.pack_into('<i', b, 0x7c, 0)             # clientNum
    struct.pack_into('<i', b, 0x80, 0)             # team
    struct.pack_into('<i', b, 0x84, 1)             # archived
    for off, fmt, v in patches:
        struct.pack_into(fmt, b, off, *(v if isinstance(v, tuple) else (v,)))
    return bytes(b)


def fields():
    """(name, index, setter, getter) from GameFields.g.cs HudElemFields."""
    text = open(os.path.join(HERE, '..', '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GameFields.g.cs'),
                encoding='utf-8').read()
    section = text[text.index('HudElemFields'):]
    section = section[:section.index('];')]
    out = []
    for i, m in enumerate(re.finditer(r'new\("([^"]+)", \[([^\]]*)\]\)', section)):
        words = [int(w.strip(), 16) for w in m.group(2).split(',')]
        out.append((m.group(1), i, words[6], words[7]))
    return out


def methods():
    path = os.path.join(HERE, '..', 'Source', 'T6Content', 'Gsc', 'GscBuiltins.g.cs')
    text = open(path).read()
    section = text[text.index('hudelem_methods'):]
    section = section[:section.index('];')]
    return {m.group(1): int(m.group(2), 16)
            for m in re.finditer(r'new\("([^"]+)", 0x[0-9a-f]+, -?\d+, -?\d+, 0x([0-9a-f]+), \d\)', section)}


NAN = float('nan')
INF = float('inf')


def cases():
    """(kind, target, args, level_time, blob, sound) with kind 'field-set' / 'field-get' (target = field name) or
    'method' (target = method name)."""
    F, I, S, V = 'f', 'i', 's', 'v'
    out = []
    plain = base_blob()

    def add(kind, target, args, level=5000, blob=plain, sound=0):
        out.append((kind, target, list(args), level, blob, sound))

    alphas = [0.0, -0.0, 0.5, 1.0, 0.998, 0.0005, 0.0019607843, 0.0019607844, 0.003, 0.75, 1.0000001, 0.9999999, -1e-9,
              2.0, 255.0 / 256.0, 3.4e38, -3.4e38, NAN, INF, -INF, 0.25, 0.333333, 0.9, 0.4999, 0.502]
    for name in ('alpha', 'glowalpha'):
        for x in alphas:
            add('field-set', name, [(F, x)])
        for x in (0, 1, -1, 2, 100000, -100000, 2147483647):
            add('field-set', name, [(I, x)])
        add('field-get', name, [])
        add('field-get', name, [], blob=base_blob([(0x1b, 'B', 0), (0x47, 'B', 255)]))
    vectors = [(0.0, 0.0, 0.0), (1.0, 1.0, 1.0), (0.5, 0.25, 0.75), (0.0019607843, 0.0019607844, 0.9999999), (-0.1, 1.5, 0.4999),
               (2.0, -1.0, 0.25), (NAN, 0.5, INF), (0.998, 0.999, 0.001), (0.3, 0.6, 0.9)]
    for name in ('color', 'glowcolor'):
        for v in vectors:
            add('field-set', name, [(V, v)])
        add('field-get', name, [])
    for x in (0.0, -1.0, 0.5, 1.0, 2.0, 4.2, 4.2000003, 4.1999998, 4.20000076, 5.0, 1e30, NAN, INF, -INF, -0.0, 1e-30):
        add('field-set', 'fontscale', [(F, x)])
    for x in (0, 1, 3, -2):
        add('field-set', 'fontscale', [(I, x)])
    for name, words in (('font', ['default', 'bigfixed', 'smallfixed', 'objective', 'big', 'small', 'extrabig', 'extrasmall']),
                        ('alignx', ['left', 'center', 'right']), ('aligny', ['top', 'middle', 'bottom']),
                        ('horzalign', ['subleft', 'left', 'center', 'right', 'fullscreen', 'noscale', 'alignto640',
                                       'center_safearea', 'user_left', 'user_center', 'user_right']),
                        ('vertalign', ['subtop', 'top', 'middle', 'bottom', 'fullscreen', 'noscale', 'alignto480',
                                       'center_safearea', 'user_top', 'user_center', 'user_bottom'])):
        for w in words:
            add('field-set', name, [(S, w)])
        add('field-set', name, [(S, words[-1].upper())])
        add('field-set', name, [(S, 'nope')])
        add('field-set', name, [(S, '')])
        add('field-set', name, [(I, 3)])
        add('field-get', name, [])
        add('field-get', name, [], blob=base_blob([(0x71, 'B', 6), (0x72, 'B', 0x0a), (0x73, 'B', 0x57)]))
    for name in ('foreground', 'hidewhendead', 'hidewheninkillcam', 'hidewhenindemo', 'immunetodemogamehudsettings',
                 'immunetodemofreecamera', 'hidewhileremotecontrolling', 'hidewheninmenu', 'hidewheninscope',
                 'fadewhentargeted', 'font3duseglowcolor', 'showplayerteamhudelemtospectator'):
        for v in (0, 1, 2, -1):
            add('field-set', name, [(I, v)])
        add('field-set', name, [(F, 0.5)])
        add('field-get', name, [])
        add('field-get', name, [], blob=base_blob([(0x4c, 'I', 0xffffffff)]))
        add('field-get', name, [], blob=base_blob([(0x4c, 'I', 0)]))
    for flags in (0, 8, 0x10, 0x18, 0x1234):
        blob = base_blob([(0x4c, 'I', flags)])
        for w in ('normal', 'shadowed', 'shadowedmore', 'NORMAL', 'bad', ''):
            add('field-set', 'fontstyle3d', [(S, w)], blob=blob)
        add('field-get', 'fontstyle3d', [], blob=blob)
    for v in (0, 1, 300, -1, 255, 128):
        add('field-set', 'archived', [(I, v)])
        add('field-set', 'ui3dwindow', [(I, v)])
    add('field-get', 'ui3dwindow', [])
    add('field-get', 'ui3dwindow', [], blob=base_blob([(0x79, 'B', 255)]))
    add('field-get', 'archived', [])

    # methods: entref (1 << 16) | 0
    times = [0.0, -0.0, 0.0004, 0.0005, 0.0006, 0.001, 0.0015, 0.0025, 0.01, 0.0501, 0.5, 1.0, 1.001, 1.5, 2.5, 3.0, 59.99,
             60.0, 60.5, 61.0, 100.0, -1.0, -0.001, 1e10, 3.4e38, NAN, INF, -INF, 0.00049999, 1234.5678, 2147483.0,
             65.535, 65.536, 32.767, 32.768]
    for name in ('settimer', 'settimerup', 'settenthstimer', 'settenthstimerup'):
        for x in times:
            add('method', name, [(F, x)])
        for x in (0, 1, -1, 7, 2147483647, -2147483648):
            add('method', name, [(I, x)])
    for name in ('setclock', 'setclockup'):
        for t in (0.0, 0.0005, 5.0, 2.5, -1.0, 1e10, 1.001):
            for d in (0.0, 0.0004, 10.0, -2.0, 0.0005, 1.001):
                add('method', name, [(F, t), (F, d), (S, '')])
        add('method', name, [(F, 5.0), (F, 10.0), (S, ''), (I, 16), (I, 32)])
        add('method', name, [(F, 5.0), (F, 10.0), (S, ''), (I, -1), (I, 32)])
        add('method', name, [(F, 5.0), (F, 10.0), (S, ''), (I, 16), (I, -32)])
        add('method', name, [(F, 5.0), (F, 10.0), (S, ''), (I, 70000), (I, 65536)])
    for x in (0.0, -0.0, 3.5, -2.25, 1e30, NAN, INF, 123456.789):
        add('method', 'setvalue', [(F, x)])
    add('method', 'setvalue', [(I, 7)])
    add('method', 'setvalue', [(F, 3.5)], blob=base_blob([(0x70, 'B', 7)]))
    add('method', 'setwaypoint', [(I, 12)])
    add('method', 'setwaypoint', [(I, -3), (S, '')])
    add('method', 'setwaypoint', [(I, 4), (S, ''), (I, 77)])
    add('method', 'setwaypoint', [(I, 4), (S, ''), (I, 77), (I, 1)])
    add('method', 'setwaypoint', [(I, 4), (S, ''), (I, 77), (I, 0)])
    for name in ('fadeovertime', 'scaleovertime', 'moveovertime', 'changefontscaleovertime'):
        for x in times:
            args = [(F, x)]
            if name == 'scaleovertime':
                args += [(I, 100), (I, -7)]
            add('method', name, args)
        for x in (1, 0, 61, 7):
            args = [(I, x)]
            if name == 'scaleovertime':
                args += [(I, 640), (I, 480)]
            add('method', name, args)
    # fades / scales / font changes in progress (the lerp)
    fade = [(0x54, 'h', 1000), (0x20, 'i', 4000)]
    for level in (3900, 4000, 4250, 4500, 4999, 5000, 5100):
        for colors in (((0xff, 0, 0x80, 0x10), (0, 0xff, 0x40, 0xf0)), ((10, 20, 30, 40), (200, 100, 50, 0))):
            blob = base_blob(fade + [(0x1c, '4B', colors[0]), (0x18, '4B', colors[1])])
            add('method', 'fadeovertime', [(F, 1.0)], level=level, blob=blob)
    for level in (3400, 3500, 3750, 4000, 4499, 4500, 4600):
        blob = base_blob([(0x52, 'h', 1000), (0x14, 'i', 3500), (0x0c, 'f', 4.0), (0x10, 'f', 1.0)])
        add('method', 'changefontscaleovertime', [(F, 0.25)], level=level, blob=blob)
        blob = base_blob([(0x52, 'h', 333), (0x14, 'i', 3500), (0x0c, 'f', 0.3), (0x10, 'f', 2.7)])
        add('method', 'changefontscaleovertime', [(F, 2.0)], level=level, blob=blob)
    for level in (5000, 123456):
        add('method', 'moveovertime', [(F, 1.0)], level=level)
        add('method', 'reset', [], level=level)
    # fx time setters
    for name, count in (('setpulsefx', 3), ('setcod7decodefx', 3), ('settypewriterfx', 3), ('setredactfx', 4)):
        for args in ([0, 0, 0, 0], [1, 2, 3, 4], [-1, 2, 3, 4], [1, -2, 3, 4], [1, 2, -3, 4], [1, 2, 3, -4], [65535, 65536, 70000, 100000],
                     [2147483647, 0, 0, 0]):
            params = [(I, v) for v in args[:count]]
            for sound, client in ((0, 0), (30, 0), (31, 0), (32, 0), (0x1f, 1), (0x20, 0), (0x8000001f, 0), (0xfffffff1, 0)):
                if name != 'setpulsefx' and sound:
                    continue
                add('method', name, params, sound=sound,
                    blob=base_blob([(0x7c, 'i', client)]))
            if name == 'setpulsefx':
                add('method', name, params, blob=base_blob([(0x7c, 'i', 0x3ff)]))
    return out


STRNCAT = 0xa73f90
_original_msvc_g = base.msvc_g


def _msvc_g_with_specials(d):
    """The VS2010 CRT prints infinities as 1.#INF / -1.#INF and NaNs as 1.#QNAN / -1.#IND (Python prints inf / nan)."""
    if d != d:
        return '-1.#IND' if struct.pack('<d', d)[7] & 0x80 else '1.#QNAN'
    if d in (float('inf'), float('-inf')):
        return '1.#INF' if d > 0 else '-1.#INF'
    return _original_msvc_g(d)


base.msvc_g = _msvc_g_with_specials
_original_sprintf = base.Machine._sprintf


def _sprintf_with_strings(self, uc, address, size, user):
    """The string-table format of HudElem_SetEnumString ("%s" twice); every other format is the base machine's."""
    esp = uc.reg_read(base.UC_X86_REG_ESP) if hasattr(base, 'UC_X86_REG_ESP') else uc.reg_read(o.UC_X86_REG_ESP)
    ret, buf, fmt = struct.unpack('<III', uc.mem_read(esp, 12))
    text = t6mp_image.image_cstr(fmt)
    if b'%s' not in text:
        return _original_sprintf(self, uc, address, size, user)
    args = struct.unpack('<II', uc.mem_read(esp + 12, 8))
    strings = [bytes(uc.mem_read(a, 0x400)).split(b'\x00')[0].decode('latin1') for a in args]
    out = text.decode('latin1').replace('%s', '\x00')
    for piece in strings:
        out = out.replace('\x00', piece, 1)
    uc.mem_write(buf, out.encode('latin1') + bytes(1))
    uc.reg_write(o.UC_X86_REG_EAX, len(out))
    uc.reg_write(o.UC_X86_REG_ESP, esp + 4)
    uc.reg_write(o.UC_X86_REG_EIP, ret)


base.Machine._sprintf = _sprintf_with_strings


class HudOracle(o.Oracle):
    def __init__(self):
        super().__init__()
        self.m.uc.mem_write(LEVEL_CLIENTS, u32(CLIENTS))
        self.m.uc.hook_add(o.UC_HOOK_CODE, self._strncat, begin=STRNCAT, end=STRNCAT)

    def _strncat(self, uc, address, size, user):
        esp = uc.reg_read(o.UC_X86_REG_ESP)
        ret, dest, src, count = struct.unpack('<IIII', uc.mem_read(esp, 16))
        d = bytes(uc.mem_read(dest, 0x900)).split(b'\x00')[0]
        s = bytes(uc.mem_read(src, 0x400)).split(b'\x00')[0][:count]
        uc.mem_write(dest + len(d), s + bytes(1))
        uc.reg_write(o.UC_X86_REG_EAX, dest)
        uc.reg_write(o.UC_X86_REG_ESP, esp + 4)
        uc.reg_write(o.UC_X86_REG_EIP, ret)

    def run_hud(self, handler, call_args, vm_args, level_time, blob, sound):
        m = self.m
        uc = m.uc
        uc.mem_write(HUDELEMS, blob)
        for c in range(2):
            uc.mem_write(CLIENTS + c * CLIENT_SIZE + SOUND_ID, u32(0))
        client = struct.unpack_from('<i', blob, 0x7c)[0]
        if client in (0, 1):
            uc.mem_write(CLIENTS + client * CLIENT_SIZE + SOUND_ID, u32(sound))
        self.w32(LEVEL_TIME, level_time)
        stack = o.VM_PUB + o.STACK
        self.w32(o.VM_PUB + o.MAXSTACK, stack + 2047 * 8)
        self.vec_next = o.VECTORS
        values = [self.value(k, v) for k, v in vm_args]
        top = stack
        for vtype, u in reversed(values):
            top += 8
            self.w32(top, vtype)
            self.w32(top + 4, u)
        self.w32(o.VM_PUB + o.TOP, top)
        self.w32(o.VM_PUB + o.OUTPARAM, len(values))
        self.w32(o.VM_PUB + o.INPARAM, 0)
        self.error = None
        self.w32(o.VAR_PUB + 8, 0)
        self.w32(o.VAR_PUB + 0xc, 0)
        m.call(handler, call_args)
        if self.error is not None:
            result = 'error:%s' % self.error
        elif m.u32(o.VM_PUB + o.INPARAM) != 1:
            result = 'none'
        else:
            t = m.u32(o.VM_PUB + o.TOP)
            result = o.fmt_value(m, m.u32(t), m.u32(t + 4))
        after = bytes(uc.mem_read(HUDELEMS, HE_SIZE)).hex()
        ps = m.u32(CLIENTS + (client if client in (0, 1) else 0) * CLIENT_SIZE + SOUND_ID)
        if self.error is None:
            if m.u32(o.VM_PUB + o.OUTPARAM) != 0:
                m.call(0x403360, (0,))
            while m.u32(o.VM_PUB + o.TOP) > stack:
                t = m.u32(o.VM_PUB + o.TOP)
                m.call(0x6edb20, (0, m.u32(t), m.u32(t + 4)))
                self.w32(o.VM_PUB + o.TOP, t - 8)
        else:
            self.w32(o.VM_PUB + o.TOP, stack)
            self.w32(o.VM_PUB + o.INPARAM, 0)
            self.w32(o.VM_PUB + o.OUTPARAM, 0)
        return '%s | %s | ps%08x' % (result, after, ps)


def fmt_args(args):
    return ', '.join(o.fmt_arg(k, v) for k, v in args)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe'))
    ap.add_argument('--list', action='store_true')
    ap.add_argument('--emit-cs', default=None)
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    flist = {name: (i, setter, getter) for name, i, setter, getter in fields()}
    mlist = methods()
    oracle = HudOracle()
    lines, rows = [], []
    for kind, target, args, level, blob, sound in cases():
        if kind == 'method':
            result = oracle.run_hud(mlist[target], (0x10000,), args, level, blob, sound)
            address = mlist[target]
        else:
            index, setter, getter = flist[target]
            address = setter if kind == 'field-set' else getter
            if address == 0:
                continue                          # the generic accessors (GScr_Get/SetGenericField): not a callback
            result = oracle.run_hud(address, (HUDELEMS, index), args, level, blob, sound)
        lines.append('%s %s(%s) t=%d s=%d blob=%s -> %s' % (kind, target, fmt_args(args), level, sound,
                                                              hashlib.sha1(blob).hexdigest()[:8], result))
        rows.append((kind, target, [o.arg_token(k, v) for k, v in args], level, blob.hex(), sound, result))
    if a.list:
        print('\n'.join(lines))
    digest = hashlib.sha1('\n'.join(lines).encode()).hexdigest()
    print('hudelem %d cases sha1 %s' % (len(lines), digest))
    if a.emit_cs:
        out = ['// <auto-generated>',
               '// Tools/hudelem_oracle.py --emit-cs: t6mp\'s own hud elem field callbacks / methods on these parameters (unicorn).',
               '// Do not edit; regenerate.',
               '// </auto-generated>',
               'namespace T6.Game;',
               '',
               'internal static class HudElemOracle',
               '{',
               '    public const string Sha1 = "%s";' % digest,
               '',
               '    /// <summary>(kind, target, arguments, level.time, the hud elem before (hex), ps.hudElemLastAssignedSoundID before, result).</summary>',
               '    public static readonly (string Kind, string Target, string[] Args, int Level, string Blob, uint Sound, string Result)[] Cases =',
               '    [']
        for kind, target, args, level, blob, sound, result in rows:
            out.append('        (%s, %s, [%s], %d, "%s", %du, %s),' % (o.cs_literal(kind), o.cs_literal(target),
                                                                  ', '.join(o.cs_literal(x) for x in args), level, blob, sound,
                                                                  o.cs_literal(result)))
        out += ['    ];', '}']
        open(a.emit_cs, 'w', encoding='utf-8', newline='\n').write('\n'.join(out) + '\n')


if __name__ == '__main__':
    main()
