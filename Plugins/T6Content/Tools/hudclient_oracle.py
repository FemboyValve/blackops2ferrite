#!/usr/bin/env python3
"""
Oracle for lane G4 / the client's native 2D hud elem pass (Docs/T6HudPort.md, C2): runs t6mp's own layout functions in
unicorn on hand-built structures and prints what each leaves behind. The C# suite `T6ContentTests hud-draw <install>`
replays the same cases through the port (Source/T6ContentTests/HudDrawOracle.g.cs is this script's --emit-cs output) and
compares bit for bit.

Functions (t6mp; register calling conventions read from the disassembly):
  004557d0 ScrPlace_ApplyX / 004f39b0 ScrPlace_ApplyY      cdecl (scrPlace, v, align), result ST0
  007a47b0 GetHudElemOrg      eax = alignScreen, ecx = alignOrg, stack (scrPlace, x, y, width, height, &orgX, &orgY)
  007a4a30 OffsetHudElemY     ecx = elem, esi = cghe, stack (offsetY), result XMM0
  007a4840 SetHudElemPos      esi = elem, edi = cghe, stack (scrPlace)
  007a4550 HudElemMaterialWidth / 007a4680 HudElemMaterialHeight   esi = elem, stack (scrPlace, cghe), result XMM0
  007a4390 HudElemTimerString / 007a4460 HudElemTenthsTimerString  eax = elem, ecx = timeNow, result va buffer
  007a50c0 HudElemColorToVec4  eax = colour bytes, esi = out vec4 (cl_paused dvar 02562b70, hudElemPausedBrightness 010a38ac)
  0065e7d0 ScrPlace_SetupFloatViewport  stack (scrPlace, x, y, w, h, unused float, splitScreen)
  00434570 UI_TextWidth is not here (it needs fonts); 00533c20 UI_GetFontHandle (font globals are sentinels)

Globals the cases set: cg_hudSplitscreenScale 012c23fc, the UI3D override flag 0360cd8c (0), the display 011d0744 /
011d0748, aspectRatioDisplayPixel 011d076c, the safe area dvars 012c22fc (vertical) / 012c237c (horizontal), r_dualPlayEnable
03455b70, cgArray 0113f18c (0), primaryLocalClient 00d52b40 and the controller table 02560874 (profile not initialised).
The FPU is as the Windows process starts it: x87 control word 0x27f, MXCSR 0x1f80.

Usage: python Tools/hudclient_oracle.py [--t6mp PATH] [--list] [--emit-cs PATH]
"""
import argparse
import hashlib
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_strings_oracle as base  # noqa: E402
from unicorn.x86_const import (UC_X86_REG_EAX, UC_X86_REG_ECX, UC_X86_REG_EDX, UC_X86_REG_ESI, UC_X86_REG_EDI,  # noqa: E402
                               UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_FPCW, UC_X86_REG_MXCSR, UC_X86_REG_XMM0,
                               UC_X86_REG_FPSW, UC_X86_REG_FP0)
from unicorn import UC_HOOK_CODE  # noqa: E402

base.IMPORT_MODEL.setdefault('timeGetTime', (0, lambda m, arg: 1000))

G = 0x12c23fc          # cg_hudSplitscreenScale
OVERRIDE = 0x360cd8c
DISPLAY_W, DISPLAY_H, ASPECT = 0x11d0744, 0x11d0748, 0x11d076c
SAFE_V, SAFE_H, DUAL = 0x12c22fc, 0x12c237c, 0x3455b70
CGARRAY = 0x113f18c
VA = 0x539660
SCRATCH = base.SCRATCH
PLACE = SCRATCH + 0x1000       # a ScreenPlacement (0x7c)
ELEM = SCRATCH + 0x1100        # a hudelem_s (0x7c)
CGHE = SCRATCH + 0x1200        # a cg_hudelem_t (0x240)
OUT = SCRATCH + 0x1600
DVARS = SCRATCH + 0x2000       # fake dvar_t records (0x40 bytes each)
VABUF = SCRATCH + 0x3000
FONT = SCRATCH + 0x10000          # a Font_s with its glyphs and kerning pairs
TEXT = SCRATCH + 0x4000
TESS_VERTS, TESS_COUNT = 0x3643860, 0x3a4382c   # tess.verts (0x20 each), tess.vertexCount
DRAWTEXT2D = 0x7460d0
STUBS = (0x750ef0, 0x750f60, 0x73fda0, 0x497ea0, 0x50ef90)   # R_TessBegin-style material bind, tess flush, state set
MAT_MAIN, MAT_GLOW = 0xaa000010, 0xaa000020


def f32(bits):
    return struct.unpack('<f', struct.pack('<I', bits & 0xffffffff))[0]


def bits(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


class Lcg:
    def __init__(self, seed):
        self.x = seed

    def next(self):
        self.x = (self.x * 1103515245 + 12345) & 0x7fffffff
        return self.x

    def f(self, lo, hi):
        return lo + (hi - lo) * ((self.next() >> 8) % 100001) / 100000.0


class Oracle:
    def __init__(self):
        self.m = base.Machine()
        uc = self.m.uc
        uc.reg_write(UC_X86_REG_FPCW, 0x27f)
        uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)
        uc.hook_add(UC_HOOK_CODE, self._va, begin=VA, end=VA)
        self.binds = []
        for stub in STUBS:
            uc.hook_add(UC_HOOK_CODE, self._ret, begin=stub, end=stub)
        self.w32(OVERRIDE, 0)
        self.w32(CGARRAY, 0)

    def w32(self, a, v):
        self.m.uc.mem_write(a, struct.pack('<I', v & 0xffffffff))

    def wf(self, a, v):
        self.m.uc.mem_write(a, struct.pack('<f', v))

    def rf(self, a):
        return struct.unpack('<f', bytes(self.m.uc.mem_read(a, 4)))[0]

    def _va(self, uc, address, size, user):
        # va(fmt, ...): the integer formats HudElem*TimerString use ("%02i", "%i"): one buffer, no ring.
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret = struct.unpack('<I', uc.mem_read(esp, 4))[0]
        fmt = t6mp_image.image_cstr(struct.unpack('<I', uc.mem_read(esp + 4, 4))[0]).decode('latin1')
        args = list(struct.unpack('<6i', uc.mem_read(esp + 8, 24)))
        out, i = '', 0
        k = 0
        while k < len(fmt):
            if fmt[k] == '%':
                k += 1
                width = ''
                while fmt[k].isdigit():
                    width += fmt[k]
                    k += 1
                assert fmt[k] == 'i'
                v = args[i]
                i += 1
                out += ('%0*d' % (int(width), v)) if width.startswith('0') else '%d' % v
            else:
                out += fmt[k]
            k += 1
        uc.mem_write(VABUF, out.encode('latin1') + b'\0')
        uc.reg_write(UC_X86_REG_EAX, VABUF)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def _ret(self, uc, address, size, user):
        # a render-thread routine (material/tech binding, tess flush) with no effect on the vertices: return at once.
        esp = uc.reg_read(UC_X86_REG_ESP)
        if address == 0x750ef0:
            # the material bind: esi = material; remember it with the vertex count it starts at
            self.binds.append((uc.reg_read(UC_X86_REG_ESI), struct.unpack('<I', uc.mem_read(TESS_COUNT, 4))[0]))
        if address == 0x497ea0:
            # UI_DrawTextWithEffects(text, maxChars, font, x, y, w, xScale, yScale, &color, style, &glow, m1, m2, birth, letter,
            # decayStart, decayDuration): the arguments, with the two vec4s read through their pointers
            args = list(struct.unpack('<17I', uc.mem_read(esp + 4, 68)))
            color = struct.unpack('<4I', uc.mem_read(args[8], 16))
            glow = struct.unpack('<4I', uc.mem_read(args[10], 16))
            args[0] = 0
            self.drawn = args[:8] + list(color) + [args[9]] + list(glow) + args[11:]
        uc.reg_write(UC_X86_REG_EIP, struct.unpack('<I', uc.mem_read(esp, 4))[0])
        uc.reg_write(UC_X86_REG_ESP, esp + 4)

    def st0(self):
        uc = self.m.uc
        top = (uc.reg_read(UC_X86_REG_FPSW) >> 11) & 7
        mant, exp = uc.reg_read(UC_X86_REG_FP0 + top)
        sign = -1.0 if exp & 0x8000 else 1.0
        e = exp & 0x7fff
        if e == 0 and mant == 0:
            return 0.0
        return sign * mant * 2.0 ** (e - 16383 - 63)

    def xmm0(self):
        return self.m.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff

    def call(self, fn, args=(), **regs):
        uc = self.m.uc
        for name, reg in (('esi', UC_X86_REG_ESI), ('edi', UC_X86_REG_EDI)):
            uc.reg_write(reg, regs.get(name, 0) & 0xffffffff)
        return self.m.call(fn, args, eax=regs.get('eax'), ecx=regs.get('ecx'), edx=regs.get('edx'))

    def set_globals(self, g=1.0, display=(1280, 720), aspect=1.0):
        self.wf(G, g)
        self.w32(DISPLAY_W, display[0])
        self.w32(DISPLAY_H, display[1])
        self.wf(ASPECT, aspect)

    def blob(self, a, data):
        self.m.uc.mem_write(a, data)


def place_blob(r, split=1.0):
    v = [r.f(0.5, 2.5), r.f(0.5, 2.5),          # scaleVirtualToReal
         r.f(1.0, 3.0), r.f(1.0, 3.0),          # scaleVirtualToFull
         r.f(0.5, 1.5), r.f(0.5, 1.5),          # scaleRealToVirtual
         r.f(-20, 20), r.f(-20, 20),            # virtualViewableMin
         r.f(600, 700), r.f(440, 520),          # virtualViewableMax
         r.f(-20, 20), r.f(-20, 20),            # virtualTweakableMin
         r.f(600, 700), r.f(440, 520),          # virtualTweakableMax
         r.f(0, 40), r.f(0, 40),                # realViewportBase
         r.f(1200, 1400), r.f(700, 800),        # realViewportSize
         r.f(600, 700), r.f(350, 400),          # realViewportMid
         r.f(0, 60), r.f(0, 60),                # realViewableMin
         r.f(1200, 1300), r.f(660, 720),        # realViewableMax
         r.f(0, 60), r.f(0, 60),                # realTweakableMin
         r.f(1200, 1300), r.f(660, 720),        # realTweakableMax
         r.f(0, 100), r.f(0, 50),               # subScreen
         split]
    return struct.pack('<31f', *v)


def elem_blob(r, typ=1, **kw):
    b = bytearray(0x7c)
    struct.pack_into('<f', b, 0x00, kw.get('x', r.f(-100, 700)))
    struct.pack_into('<f', b, 0x04, kw.get('y', r.f(-100, 500)))
    struct.pack_into('<i', b, 0x14, kw.get('fontScaleStartTime', 5000))
    struct.pack_into('<i', b, 0x24, kw.get('scaleStartTime', 5000))
    struct.pack_into('<f', b, 0x28, kw.get('fromX', r.f(-100, 700)))
    struct.pack_into('<f', b, 0x2c, kw.get('fromY', r.f(-100, 500)))
    struct.pack_into('<i', b, 0x30, kw.get('moveStartTime', 5000))
    struct.pack_into('<i', b, 0x34, kw.get('time', 9000))
    struct.pack_into('<h', b, 0x52, kw.get('fontScaleTime', 0))
    struct.pack_into('<h', b, 0x58, kw.get('width', 0))
    struct.pack_into('<h', b, 0x5a, kw.get('height', 0))
    struct.pack_into('<h', b, 0x5c, kw.get('fromWidth', 0))
    struct.pack_into('<h', b, 0x5e, kw.get('fromHeight', 0))
    struct.pack_into('<h', b, 0x60, kw.get('scaleTime', 0))
    struct.pack_into('<h', b, 0x62, kw.get('moveTime', 0))
    b[0x70] = typ
    b[0x72] = kw.get('alignOrg', 0)
    b[0x73] = kw.get('alignScreen', 0)
    b[0x76] = kw.get('fromAlignOrg', 0)
    b[0x77] = kw.get('fromAlignScreen', 0)
    return bytes(b)


def cghe_blob(r, timeNow=5400, fontHeight=None, width=None, height=None):
    b = bytearray(0x240)
    struct.pack_into('<f', b, 0x00, r.f(-50, 50))
    struct.pack_into('<f', b, 0x04, r.f(-50, 50))
    struct.pack_into('<f', b, 0x0c, width if width is not None else r.f(0, 300))
    struct.pack_into('<f', b, 0x10, height if height is not None else r.f(0, 80))
    struct.pack_into('<f', b, 0x224, fontHeight if fontHeight is not None else r.f(10, 60))
    struct.pack_into('<i', b, 0x238, timeNow)
    return bytes(b)


def font_blob():
    """A Font_s (0x24) at FONT: glyphs[0..95] are letters 0x20..0x7f in order, then glyphs for 0xe9, 0x20ac, 0x3b1 (sorted by
    letter, the binary search of R_GetCharacterGlyph), then 4 kerning pairs sorted by (first, second)."""
    r = Lcg(777)
    letters = list(range(0x20, 0x80)) + [0xe9, 0x20ac, 0x3b1]
    glyphs = bytearray()
    for i, letter in enumerate(letters):
        x0 = (r.next() >> 4) % 9 - 3
        y0 = -((r.next() >> 4) % 22) + 2
        dx = 8 + (r.next() >> 4) % 20
        pw = 6 + (r.next() >> 4) % 20
        ph = 8 + (r.next() >> 4) % 24
        s0 = (i % 16) / 16.0
        t0 = (i // 16) / 16.0
        glyphs += struct.pack('<HbbBBBx4f', letter, x0, y0, dx, pw, ph, s0, t0, s0 + 1 / 16.0, t0 + 1 / 16.0)
    pairs = [(ord('A'), ord('V'), -2), (ord('T'), ord('o'), -3), (ord('V'), ord('a'), -1), (ord('W'), ord('e'), 2)]
    kern = b''.join(struct.pack('<HHi', a, b, k) for a, b, k in pairs)
    glyph_addr = FONT + 0x100
    kern_addr = FONT + 0x2000
    header = struct.pack('<IiiiiIIII', 0, 40, 1, len(letters), len(pairs), MAT_MAIN, MAT_GLOW, glyph_addr, kern_addr)
    blob = bytearray(0x2100)
    blob[0:len(header)] = header
    blob[0x100:0x100 + len(glyphs)] = glyphs
    blob[0x2000:0x2000 + len(kern)] = kern
    return bytes(blob)


FONT_BLOB = font_blob()

TEXT_CASES = [
    b'Hello', b'AVATAR Wow', b'Two\nlines', b'^1Red^2Green^7White ^6x^0y', b'a^^b', b'Caf\xc3\xa9 \xe2\x82\xac \xce\xb1',
    b'  spaces  ', b'x', b'^5Cyan and ^3yellow then ^0black\nsecond ^4line', b'Tab\tChar', b'a^zb', b'End^',
]


def text_cases(r):
    out = []
    for text in TEXT_CASES:
        for flags in (0, 4, 0xc, 1, 5, 0x10, 0x14, 0x30, 0x34, 0x3c):
            for xs, ys in ((1.0, 1.0), (0.6, 0.6), (1.7, 0.9)):
                for rot in ((0.0, 1.0), (0.25881904, 0.9659258)):
                    out.append(('text2d', dict(text=text, x=r.f(0, 600), y=r.f(20, 400), w=1.0, xScale=xs, yScale=ys, sin=rot[0],
                                               cos=rot[1], color=[0xffffffff, 0x80ffcc33, 0x40102030][r.next() % 3],
                                               maxChars=[0x7fffffff, 3][r.next() % 2], flags=flags, glow=0x66aa4411,
                                               param15=0.0)))
    return out


def run_text(o, a):
    uc = o.m.uc
    o.blob(FONT, FONT_BLOB)
    o.blob(TEXT, a['text'] + bytes(4))
    o.binds.clear()
    o.w32(TESS_COUNT, 0)
    o.w32(0x3a43828, 0)
    o.w32(0x360cb04, 0xff10c0ff)
    o.w32(0x360cb08, 0xffff8020)
    args = [TEXT, bits(a['x']), bits(a['y']), bits(a['w']), FONT, bits(a['xScale']), bits(a['yScale']), bits(a['sin']), bits(a['cos']),
            a['color'], a['maxChars'], a['flags'], 0, 0, bits(a['param15']), a['glow'], 0, 0, 0, 0, 0, 0, 0, 0]
    o.call(DRAWTEXT2D, args)
    n = o.m.u32(TESS_COUNT)
    verts = []
    for i in range(n):
        v = bytes(uc.mem_read(TESS_VERTS + i * 0x20, 0x20))
        x, y = struct.unpack_from('<ff', v, 0)
        color = struct.unpack_from('<I', v, 0x10)[0]
        s, t = struct.unpack_from('<ff', v, 0x14)
        verts.append((x, y, s, t, color))
    quads = []
    for q in range(0, n, 4):
        material = [m for m, at in o.binds if at <= q][-1]
        # backend vertices 0, 1, 3, 2 are the sink's corners 0, 1, 2, 3
        corners = ' '.join('%08x,%08x,%08x,%08x' % (bits(verts[q + k][0]), bits(verts[q + k][1]), bits(verts[q + k][2]),
                                                    bits(verts[q + k][3])) for k in (0, 1, 3, 2))
        quads.append('%08x %08x %s' % (material, verts[q][4], corners))
    return '%d|%s' % (n // 4, '|'.join(quads))


def text_digest(result):
    """The generated file keeps the quad count and a digest (the full quads are --list's output)."""
    return '%s|%s' % (result.split('|', 1)[0], hashlib.sha1(result.encode()).hexdigest())


def cases():
    out = []
    r = Lcg(12345)

    # ScrPlace_ApplyX / ApplyY
    for fn, name in ((0x4557d0, 'applyx'), (0x4f39b0, 'applyy')):
        for align in range(0, 13):
            for split in (1.0, 2.0, 0.75):
                for _ in range(1):
                    out.append((name, dict(place=place_blob(r, split), value=r.f(-300, 900), align=align, g=1.0)))
    # GetHudElemOrg
    for _ in range(160):
        out.append(('getorg', dict(place=place_blob(r, r.f(0.5, 2)), alignScreen=(r.next() >> 4) % 0xb << 4 | (r.next() >> 4) % 0xb,
                                   alignOrg=(r.next() >> 3) % 3 << 2 | (r.next() >> 5) % 3, x=r.f(-100, 700), y=r.f(-100, 500),
                                   width=r.f(0, 300), height=r.f(0, 100), g=[1.0, 2.0, 0.5][r.next() % 3])))
    # OffsetHudElemY
    for _ in range(160):
        mt = [0, 0, 400, 1000][r.next() % 4]
        out.append(('offsety', dict(elem=elem_blob(r, moveTime=mt, moveStartTime=5000 + [-100, 0, 100, 200, 400, 399, 2000][r.next() % 7],
                                                   alignOrg=(r.next() >> 3) % 3 << 2 | (r.next() >> 5) % 3,
                                                   fromAlignOrg=(r.next() >> 3) % 3 << 2 | (r.next() >> 5) % 3),
                                    cghe=cghe_blob(r, timeNow=5400), offset=r.f(0, 100))))
    # SetHudElemPos
    for _ in range(260):
        mt = [0, 0, 400, 1000][r.next() % 4]
        fst = [0, 0, 500, 2000][r.next() % 4]
        out.append(('setpos', dict(place=place_blob(r, r.f(0.5, 2)),
                                   elem=elem_blob(r, moveTime=mt, moveStartTime=5000 + [-100, 0, 100, 200, 400, 399, 2000][r.next() % 7],
                                                  fontScaleTime=fst, fontScaleStartTime=5000 + [-100, 0, 200, 600][r.next() % 4],
                                                  alignScreen=(r.next() >> 4) % 0xb << 4 | (r.next() >> 4) % 0xb,
                                                  fromAlignScreen=(r.next() >> 4) % 0xb << 4 | (r.next() >> 4) % 0xb,
                                                  alignOrg=(r.next() >> 3) % 3 << 2 | (r.next() >> 5) % 3,
                                                  fromAlignOrg=(r.next() >> 3) % 3 << 2 | (r.next() >> 5) % 3),
                                   cghe=cghe_blob(r, timeNow=5400), g=[1.0, 2.0][r.next() % 2])))
    # material width / height
    for name in ('matwidth', 'matheight'):
        for _ in range(180):
            st = [0, 0, 300, 1000][r.next() % 4]
            kw = dict(width=[0, 64, 300, -5][r.next() % 4], height=[0, 64, 200][r.next() % 3],
                      fromWidth=[0, 32, 100][r.next() % 3], fromHeight=[0, 16, 50][r.next() % 3],
                      scaleTime=st, scaleStartTime=5000 + [-100, 0, 100, 250, 299, 2000][r.next() % 6],
                      alignScreen=[0x00, 0x40, 0x04, 0x44, 0x11, 0x22][r.next() % 6],
                      fromAlignScreen=[0x00, 0x40, 0x04, 0x44, 0x11, 0x22][r.next() % 6])
            out.append((name, dict(place=place_blob(r, 1.0), elem=elem_blob(r, typ=8, **kw), cghe=cghe_blob(r, timeNow=5400),
                                   g=[1.0, 2.0][r.next() % 2])))
    # timers
    for typ in (9, 10, 11, 12, 13, 14, 1, 0):
        for t in (0, 1, 999, 1000, 59999, 60000, 61000, 3599000, 3600000, 3661000, 36000000, 360000000):
            for now in (0, 500, 5000):
                for name in ('timer', 'tenths'):
                    out.append((name, dict(elem=elem_blob(r, typ=typ, time=t), now=now)))
    # colour
    for _ in range(40):
        paused = r.next() % 2
        out.append(('color', dict(rgba=r.next() & 0xffffffff, paused=paused, brightness=[0.5, 0.25, 1.0, 0.333][r.next() % 4])))
    # viewport
    for (w, h) in ((1280, 720), (1920, 1080), (1024, 768), (640, 480), (1280, 1024), (800, 600), (2560, 1080)):
        for sa in ((0.0, 0.0), (0.85, 0.85), (0.9, 0.8), (1.0, 1.0)):
            for dual in (0, 1):
                for split in (0, 1):
                    out.append(('viewport', dict(display=(w, h), viewport=(0.0, 0.0, float(w), float(h)), safe=sa, dual=dual, split=split,
                                                 aspect=1.0, g=[1.0, 2.0][split])))
        out.append(('viewport', dict(display=(w, h), viewport=(float(w) / 4, 10.0, float(w) / 2, float(h) / 2), safe=(0.85, 0.85), dual=0,
                                     split=1, aspect=float(h) / w * 1.7777778, g=2.0)))
    # DrawHudElemString: the arguments of the text command
    for _ in range(120):
        e = bytearray(elem_blob(r, typ=1, x=r.f(-50, 50), y=r.f(-50, 50), moveTime=0))
        struct.pack_into('<I', e, 0x44, r.next() & 0xffffffff)
        struct.pack_into('<i', e, 0x48, [0, 3000, 5000, 7000][r.next() % 4])
        struct.pack_into('<I', e, 0x4c, 0)
        struct.pack_into('<H', e, 0x66, 0)
        struct.pack_into('<H', e, 0x68, (r.next() >> 4) % 400)
        struct.pack_into('<H', e, 0x6a, (r.next() >> 4) % 400)
        c = bytearray(cghe_blob(r, timeNow=5400))
        struct.pack_into('<I', c, 0x21c, FONT)
        struct.pack_into('<f', c, 0x220, r.f(5, 40))
        for k in range(4):
            struct.pack_into('<f', c, 0x228 + 4 * k, r.f(0, 1))
        out.append(('hstr', dict(place=place_blob(r, r.f(0.5, 2)), elem=bytes(e), cgheb=bytes(c), text=b'Hi', paused=r.next() % 2,
                                 brightness=[0.5, 0.25, 1.0][r.next() % 3], g=[1.0, 2.0, 0.5][r.next() % 3])))
    # font handle
    for fenum in (0, 1, 2, 3, 4, 5, 6, 7, 8, 9):
        for scale in (0.1, 0.25, 0.5, 0.6, 0.7, 0.8, 1.0, 1.4, 2.0, 3.0, 0.55, 0.9):
            for small, big in ((0.5, 0.9), (0.7, 0.7), (0.563, 0.688), (0.2, 1.0)):
                out.append(('font', dict(place=place_blob(r, 1.0), enum=fenum, scale=scale, small=small, big=big,
                                         g=[1.0, 2.0][r.next() % 2])))
    out += text_cases(Lcg(4242))
    return out


def run(o, kind, a):
    m = o.m
    uc = m.uc
    o.set_globals(a.get('g', 1.0))
    if kind in ('applyx', 'applyy'):
        o.blob(PLACE, a['place'])
        o.call(0x4557d0 if kind == 'applyx' else 0x4f39b0, (PLACE, bits(a['value']), a['align']))
        return '%08x' % bits(struct.unpack('<f', struct.pack('<f', o.st0()))[0])
    if kind == 'getorg':
        o.blob(PLACE, a['place'])
        o.call(0x7a47b0, (PLACE, bits(a['x']), bits(a['y']), bits(a['width']), bits(a['height']), OUT, OUT + 4),
               eax=a['alignScreen'], ecx=a['alignOrg'])
        return '%08x %08x' % (m.u32(OUT), m.u32(OUT + 4))
    if kind == 'offsety':
        o.blob(ELEM, a['elem'])
        o.blob(CGHE, a['cghe'])
        o.call(0x7a4a30, (bits(a['offset']),), ecx=ELEM, esi=CGHE)
        return '%08x' % o.xmm0()
    if kind == 'setpos':
        o.blob(PLACE, a['place'])
        o.blob(ELEM, a['elem'])
        o.blob(CGHE, a['cghe'])
        o.call(0x7a4840, (PLACE,), esi=ELEM, edi=CGHE)
        return '%08x %08x' % (m.u32(CGHE), m.u32(CGHE + 4))
    if kind in ('matwidth', 'matheight'):
        o.blob(PLACE, a['place'])
        o.blob(ELEM, a['elem'])
        o.blob(CGHE, a['cghe'])
        o.call(0x7a4550 if kind == 'matwidth' else 0x7a4680, (PLACE, CGHE), esi=ELEM)
        return '%08x' % o.xmm0()
    if kind in ('timer', 'tenths'):
        o.blob(ELEM, a['elem'])
        ptr = o.call(0x7a4390 if kind == 'timer' else 0x7a4460, (), eax=ELEM, ecx=a['now'])
        return bytes(uc.mem_read(ptr, 64)).split(b'\0')[0].decode('latin1')
    if kind == 'color':
        # dvar_t: type (int) at +0x10 (6 = int), value at +0x18; float dvar type 2.
        o.w32(DVARS + 0x10, 6)
        o.w32(DVARS + 0x18, a['paused'])
        o.w32(0x2562b70, DVARS)
        o.w32(DVARS + 0x40 + 0x10, 2)
        o.wf(DVARS + 0x40 + 0x18, a['brightness'])
        o.w32(0x10a38ac, DVARS + 0x40)
        o.blob(OUT + 0x40, struct.pack('<I', a['rgba']))
        o.call(0x7a50c0, (), eax=OUT + 0x40, esi=OUT)
        return '%08x %08x %08x %08x' % tuple(m.u32(OUT + 4 * i) for i in range(4))
    if kind == 'viewport':
        o.set_globals(a['g'], a['display'], a['aspect'])
        # dvars: safeArea_vertical / safeArea_horizontal (float, type 2), r_dualPlayEnable (bool, type 1).
        o.w32(DVARS + 0x80 + 0x10, 2)
        o.wf(DVARS + 0x80 + 0x18, a['safe'][1])
        o.w32(SAFE_V, DVARS + 0x80)
        o.w32(DVARS + 0xc0 + 0x10, 2)
        o.wf(DVARS + 0xc0 + 0x18, a['safe'][0])
        o.w32(SAFE_H, DVARS + 0xc0)
        o.w32(DVARS + 0x100 + 0x10, 1)
        uc.mem_write(DVARS + 0x100 + 0x18, bytes([a['dual']]))
        o.w32(DUAL, DVARS + 0x100)
        # primaryLocalClient 0 with its context row (02560874: clientNum, 02560878: controller); profile flag 0.
        o.w32(0xd52b40, 0)
        o.w32(0x2560874, 0)
        o.w32(0x2560878, 0)
        uc.mem_write(0x24dc798, b'\0')
        o.blob(PLACE, bytes(0x7c))
        vx, vy, vw, vh = a['viewport']
        # a5 is a float the callers pass (the saved safe area: 006d5c20 / 005e0940); the function never reads it.
        o.call(0x65e7d0, (PLACE, bits(vx), bits(vy), bits(vw), bits(vh), 0, a['split']))
        return bytes(uc.mem_read(PLACE, 0x7c)).hex()
    if kind == 'text2d':
        return run_text(o, a)
    if kind == 'hstr':
        o.blob(PLACE, a['place'])
        o.blob(ELEM, a['elem'])
        o.blob(CGHE, a['cgheb'])
        o.blob(FONT, FONT_BLOB)
        o.blob(TEXT, a['text'] + bytes(4))
        o.w32(DVARS + 0x10, 6)
        o.w32(DVARS + 0x18, a['paused'])
        o.w32(0x2562b70, DVARS)
        o.w32(DVARS + 0x40 + 0x10, 2)
        o.wf(DVARS + 0x40 + 0x18, a['brightness'])
        o.w32(0x10a38ac, DVARS + 0x40)
        o.drawn = None
        o.call(0x7a5150, (0, PLACE, TEXT), eax=CGHE, edi=ELEM)
        if o.drawn is None:
            return 'none'
        return ' '.join('%08x' % (v & 0xffffffff) for v in o.drawn)
    if kind == 'font':
        sentinels = [0xf0000000 + i for i in range(0x30)]
        for i, addr in enumerate((0x2959384, 0x2959388, 0x295938c, 0x2959390, 0x2959394, 0x2959398, 0x295939c, 0x29593a0)):
            o.w32(addr, sentinels[i])
        o.w32(DVARS + 0x10, 2)
        o.wf(DVARS + 0x18, a['small'])
        o.w32(0x2959330, DVARS)
        o.w32(DVARS + 0x40 + 0x10, 2)
        o.wf(DVARS + 0x40 + 0x18, a['big'])
        o.w32(0x294e160, DVARS + 0x40)
        o.w32(0x294e18c, 0)
        o.blob(PLACE, a['place'])
        res = o.call(0x533c20, (PLACE, a['enum'], bits(a['scale'])))
        return '%08x' % res
    raise RuntimeError(kind)


def fmt_case(kind, a):
    parts = []
    for k, v in a.items():
        if isinstance(v, bytes):
            parts.append('%s=%s' % (k, hashlib.sha1(v).hexdigest()[:8]))
        else:
            parts.append('%s=%s' % (k, v))
    return '%s(%s)' % (kind, ', '.join(parts))


def cs_literal(s):
    return '"' + s.replace('\\', '\\\\').replace('"', '\\"') + '"'


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe'))
    ap.add_argument('--list', action='store_true')
    ap.add_argument('--emit-cs', default=None)
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    o = Oracle()
    rows, lines = [], []
    for kind, args in cases():
        result = run(o, kind, args)
        lines.append('%s -> %s' % (fmt_case(kind, args), result))
        rows.append((kind, args, text_digest(result) if kind == 'text2d' else result))
    if a.list:
        print('\n'.join(lines))
    digest = hashlib.sha1('\n'.join(lines).encode()).hexdigest()
    print('hudclient %d cases sha1 %s' % (len(lines), digest))
    if a.emit_cs:
        def enc(args):
            items = []
            for k, v in args.items():
                if k == 'cghe':
                    # x, y, width, height (+0x0 .. +0x10 as floats), fontHeight (+0x224), timeNow (+0x238)
                    xs = struct.unpack_from('<ffxxxxff', v, 0)
                    items.append('cghe=%08x,%08x,%08x,%08x,%08x,%d' % (bits(xs[0]), bits(xs[1]), bits(xs[2]), bits(xs[3]),
                                                                     struct.unpack_from('<I', v, 0x224)[0], struct.unpack_from('<i', v, 0x238)[0]))
                elif isinstance(v, bytes):
                    items.append('%s=%s' % (k, v.hex()))
                elif isinstance(v, float):
                    items.append('%s=%08x' % (k, bits(v)))
                elif isinstance(v, tuple):
                    items.append('%s=%s' % (k, ','.join('%08x' % bits(float(x)) if isinstance(x, float) else str(x) for x in v)))
                else:
                    items.append('%s=%s' % (k, v))
            return ';'.join(items)
        out = ['// <auto-generated>',
               "// Tools/hudclient_oracle.py --emit-cs: t6mp's own hud elem layout functions on these inputs (unicorn).",
               '// Do not edit; regenerate.',
               '// </auto-generated>',
               'internal static class HudDrawOracle',
               '{',
               '    public const string Sha1 = "%s";' % digest,
               '',
               '    /// <summary>The Font_s the text cases draw with (base address <see cref="FontAddress"/>; glyph and kerning',
               '    /// pointers inside it are absolute) and the two materials it names.</summary>',
               '    public const uint FontAddress = 0x%x, FontMaterial = 0x%x, FontGlowMaterial = 0x%x;' % (FONT, MAT_MAIN, MAT_GLOW),
               '    public const string FontBlob = "%s";' % FONT_BLOB.hex(),
               '',
               '    /// <summary>(kind, inputs "name=value;..." (floats and blobs as hex), result).</summary>',
               '    public static readonly (string Kind, string Args, string Result)[] Cases =',
               '    [']
        for kind, args, result in rows:
            out.append('        (%s, %s, %s),' % (cs_literal(kind), cs_literal(enc(args)), cs_literal(result)))
        out += ['    ];', '}']
        open(a.emit_cs, 'w', encoding='utf-8', newline='\n').write('\n'.join(out) + '\n')


if __name__ == '__main__':
    main()
