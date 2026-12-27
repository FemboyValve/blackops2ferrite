#!/usr/bin/env python3
"""
Oracle for the GSC VM lane C (Docs/T6GscVmContract.md): runs t6mp's own script loader and linker in unicorn over the
script objects the port linked and compares the linked bytes object by object.

Input: the folder `T6ContentTests gsc-link <install> [map] --standin <root> --dump-linked <dir>` writes (objects.txt:
every script object with the zone address the port loaded it at and its length; <server|client>/load.txt: the
scripts one session loaded, in order; linked.txt: gObjFileInfo; <address>.bin: each object after the port's link)
and the pristine objects `T6ContentTests gsc-vm dump <install> <pristine> [map]` writes, plus the NOT RETAIL stand-in.

The emulated session is the port's: SL_Init 0061a670 (MT_Init inside), GScr_LoadConsts 00565f30, Scr_InitVariables
00515480 for both instances (PMem_AllocNamed 004e59e0 answered from an emulator heap), then Scr_BeginLoadScripts
00630440 (server: user 1; client: a server Scr_BeginLoadScripts(0, 1) / Scr_EndLoadScripts 00586220 first, then
user 0) and Scr_LoadScript 0043b2c0 of each script of load.txt. Answered in Python: DB_FindXAssetHeader 0060b610
(ScriptParseTree only: the object's header, and for a name no zone has the default asset's copy, as
DB_CreateDefaultEntry makes it), Com_Error 004ecfd0 (raises), com_sv_running (02562bc8 -> a bool dvar, true), the
thread-local block the hunk code reaches through fs:[0x2c], and the text formatters Com_sprintf 0041aa60 / va 00539660
(%s / %d only: the bare image's CRT vsnprintf reaches its runtime-error path). Everything else is t6mp's code.

Objects are mapped at the port's zone address + 0x40000000 (the stand-in's 0xf01xxxxx at - 0x90000000): the t6mp image
occupies the low addresses. Before comparing, every pointer slot the linker writes (fixups, import sites, animation
chain sites) is translated back to the port's address space; every other byte compares as is.

Also compared: gObjFileInfo (the link order), the canonical string table (02dacc28 / 02da2fc0), and for each object
the port could not link (fatal.txt) the Com_Error text t6mp raises when that object is loaded alone in a fresh session
(sprintf "%d" of ReportObjLinkError answered in Python; LoadScriptGDB 0052e5b0 returns at once: a retail install has no
zone_source/english/scriptgdb.clump).

Usage: python Tools/gsc_link_oracle.py <dump dir> <pristine dir> <standin file> [--t6mp PATH]
"""
import argparse
import os
import struct
import sys

from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_strings_oracle as so  # noqa: E402

DELTA = 0x40000000
STANDIN_PORT, STANDIN_EMU = 0xf0000000, 0x60000000
PMEM, PMEM_SIZE = 0x24000000, 0x2000000
HEADERS = 0x26000000
TLS_BLOCK = 0x26800000

SL_INIT, LOAD_CONSTS, INIT_VARIABLES = 0x61a670, 0x565f30, 0x515480
BEGIN_LOAD, END_LOAD, LOAD_SCRIPT = 0x630440, 0x586220, 0x43b2c0
DB_FIND, COM_ERROR, PMEM_ALLOC = 0x60b610, 0x4ecfd0, 0x4e59e0
COM_SPRINTF, VA = 0x41aa60, 0x539660
LOAD_SCRIPT_GDB = 0x52e5b0
CANONICAL_COUNT, CANONICAL_TABLE = 0x2da2fc0, 0x2dacc28
COM_SV_RUNNING = 0x2562bc8
OBJ_FILE_INFO, OBJ_FILE_INFO_COUNT = 0x2da2fe8, 0x2db9f18
DEFAULT_NAME = 'common_scripts/default'


def to_emu(a):
    return a - STANDIN_PORT + STANDIN_EMU if a >= STANDIN_PORT else a + DELTA


def to_port(v):
    if STANDIN_EMU <= v < STANDIN_EMU + 0x10000000:
        return v - STANDIN_EMU + STANDIN_PORT
    if DELTA <= v < STANDIN_EMU:
        return v - DELTA
    return v


class ComError(Exception):
    pass


class LinkMachine(so.Machine):
    def __init__(self, objects, pristine):
        super().__init__()
        uc = self.uc
        uc.mem_map(PMEM, PMEM_SIZE)
        self.pmem = PMEM
        uc.mem_map(HEADERS, 0x800000)
        self.hdr = HEADERS
        # fs:[0x2c] -> the TLS slot array; slot [0343aa74] (0) -> a zeroed per-thread block.
        uc.mem_map(TLS_BLOCK, 0x10000)
        uc.mem_write(TLS_BLOCK, struct.pack('<I', TLS_BLOCK + 0x100))
        uc.mem_write(0x7ff00000 + 0x2c, struct.pack('<I', TLS_BLOCK))
        # com_sv_running: a bool dvar (Dvar_GetBool 00478710: type +0x10 == 1 -> current.enabled +0x18).
        dvar = self.alloc(0x60)
        uc.mem_write(dvar, bytes(0x60))
        uc.mem_write(dvar + 0x10, struct.pack('<I', 1))
        uc.mem_write(dvar + 0x18, b'\x01')
        uc.mem_write(COM_SV_RUNNING, struct.pack('<I', dvar))
        # The objects at their emulator addresses (pages merged).
        pages = set()
        for name, addr, length in objects:
            e = to_emu(addr)
            for p in range(e & ~0xfff, (e + length + 1 + 0xfff) & ~0xfff, 0x1000):
                pages.add(p)
        run = None
        for p in sorted(pages) + [None]:
            if run and p == run[1]:
                run[1] += 0x1000
                continue
            if run:
                uc.mem_map(run[0], run[1] - run[0])
            run = [p, p + 0x1000] if p is not None else None
        self.headers = {}
        for name, addr, length in objects:
            uc.mem_write(to_emu(addr), pristine[name] + b'\0')
            self.headers[name.lower()] = self.header(name, to_emu(addr), length)
        self.default = self.headers[DEFAULT_NAME]
        for address, fn in ((DB_FIND, self._db_find), (COM_ERROR, self._com_error), (PMEM_ALLOC, self._pmem_alloc),
                            (COM_SPRINTF, self._com_sprintf), (VA, self._va), (LOAD_SCRIPT_GDB, self._no_gdb)):
            uc.hook_add(UC_HOOK_CODE, fn, begin=address, end=address)
        self.va_buffer = self.alloc(0x400)

    def format(self, fmt, first):
        """The %s / %d / %i / %u / %c conversions the linker's formats use (the bare image's CRT is not initialised:
        its vsnprintf reaches the runtime-error path)."""
        out, i, k = '', 0, first
        while i < len(fmt):
            c = fmt[i]
            if c != '%':
                out += c
                i += 1
                continue
            f = fmt[i + 1]
            i += 2
            v = self.arg(k)
            k += 1
            if f == 's':
                out += self.cstr(v)
            elif f in 'di':
                out += str(struct.unpack('<i', struct.pack('<I', v))[0])
            elif f == 'u':
                out += str(v)
            elif f == 'c':
                out += chr(v & 0xff)
            else:
                raise RuntimeError('format %%%s in %r' % (f, fmt))
        return out.encode('latin1')

    def _com_sprintf(self, uc, address, size, user):
        # Com_sprintf(dest, size, fmt, ...): the formatted text truncated to size - 1; overflow is reported (it is
        # never reached by the script names of a retail install).
        dest, n, fmt = self.arg(0), self.arg(1), self.cstr(self.arg(2))
        text = self.format(fmt, 3)
        if len(text) >= n:
            raise RuntimeError('Com_sprintf overflow: %r' % text)
        uc.mem_write(dest, text + b'\0')
        self._ret(len(text))

    def _no_gdb(self, uc, address, size, user):
        # LoadScriptGDB(inst, fileInfo): <install>/zone_source/english/scriptgdb.clump does not exist on a retail
        # install (Stream_ClumpOpenFile -> -1: the function returns at once).
        self._ret(0)

    def _sprintf(self, uc, address, size, user):
        # ReportObjLinkError's sprintf(buf, "%d", line); lane A's model answers the "%g" forms.
        fmt = self.cstr(self.arg(1))
        if fmt != '%d':
            return super()._sprintf(uc, address, size, user)
        text = self.format(fmt, 2)
        uc.mem_write(self.arg(0), text + b'\0')
        self._ret(len(text))

    def _va(self, uc, address, size, user):
        text = self.format(self.cstr(self.arg(0)), 1)
        uc.mem_write(self.va_buffer, text + b'\0')
        self._ret(self.va_buffer)

    def header(self, name, buffer, length):
        """A ScriptParseTree { name, len, buffer } with its name string."""
        h = self.hdr
        raw = name.encode('latin1') + b'\0'
        self.uc.mem_write(h, struct.pack('<IiI', h + 12, length, buffer) + raw)
        self.hdr = (h + 12 + len(raw) + 3) & ~3
        return h

    def _ret(self, value):
        esp = self.uc.reg_read(UC_X86_REG_ESP)
        ret = struct.unpack('<I', self.uc.mem_read(esp, 4))[0]
        self.uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
        self.uc.reg_write(UC_X86_REG_ESP, esp + 4)
        self.uc.reg_write(UC_X86_REG_EIP, ret)

    def arg(self, i):
        esp = self.uc.reg_read(UC_X86_REG_ESP)
        return struct.unpack('<I', self.uc.mem_read(esp + 4 + 4 * i, 4))[0]

    def cstr(self, a):
        out = b''
        while True:
            c = bytes(self.uc.mem_read(a, 1))
            if c == b'\0':
                return out.decode('latin1')
            out += c
            a += 1

    def _db_find(self, uc, address, size, user):
        if self.arg(0) != 0x30:
            raise RuntimeError('DB_FindXAssetHeader of asset type %#x' % self.arg(0))
        name = self.cstr(self.arg(1))
        h = self.headers.get(name.lower())
        if h is None:
            # DB_CreateDefaultEntry: a copy of the default asset's header under the name.
            length, buffer = struct.unpack('<iI', uc.mem_read(self.default + 4, 8))
            h = self.headers[name.lower()] = self.header(name, buffer, length)
        self._ret(h)

    def _com_error(self, uc, address, size, user):
        fmt = self.cstr(self.arg(1))
        raise ComError(self.format(fmt, 2).decode('latin1') if '%' in fmt else fmt)

    def _pmem_alloc(self, uc, address, size, user):
        n, align = self.arg(0), self.arg(1)
        a = (self.pmem + align - 1) & ~(align - 1)
        self.pmem = a + n
        if self.pmem > PMEM + PMEM_SIZE:
            raise RuntimeError('PMem region exhausted')
        self._ret(a)

    def load(self, inst, script):
        self.uc.mem_write(so.SCRATCH, script.encode('latin1') + b'\0')
        return self.call(LOAD_SCRIPT, (inst, so.SCRATCH))


def pointer_slots(b):
    """Offsets of the 4-byte slots the linker writes addresses into: fixup targets, import sites (a reference's
    (site + 4) & ~3, a call's (site + 5) & ~3) and animation chain sites."""
    h = struct.unpack_from('<8x10I6H3B', b, 0)
    inc, anim, cseg, stf, exp, imp, fix, prof, csz, name, stfc, expc, impc, fixc, profc, incc, animc, flags = h[1:]
    slots = set()
    for i in range(fixc):
        slots.add(struct.unpack_from('<I', b, fix + 8 * i + 4)[0])
    o = imp
    for i in range(impc):
        n, ns, na, pc, fl = struct.unpack_from('<HHHBB', b, o)
        for k in range(na):
            site = struct.unpack_from('<I', b, o + 8 + 4 * k)[0]
            slots.add((site + 4) & ~3 if fl & 0xf == 1 else (site + 5) & ~3)
        o += 8 + 4 * na
    o = anim
    for i in range(animc):
        _, ntree, nanim, _ = struct.unpack_from('<4H', b, o)
        o += 8 + 4 * ntree
        for k in range(nanim):
            slots.add(struct.unpack_from('<I', b, o + 4)[0])
            o += 8
    return slots


def session(inst, objects, pristine):
    m = LinkMachine(objects, pristine)
    m.call(SL_INIT)
    m.call(LOAD_CONSTS)
    m.call(INIT_VARIABLES, (0,))
    m.call(INIT_VARIABLES, (1,))
    if inst == 0:
        m.call(BEGIN_LOAD, (0, 1))
    else:
        m.call(BEGIN_LOAD, (0, 1))
        m.call(END_LOAD, (0,))
        m.call(BEGIN_LOAD, (1, 0))
    return m


def run(inst, dump, objects, pristine):
    label = 'server' if inst == 0 else 'client'
    loads = [l for l in open(os.path.join(dump, label, 'load.txt')).read().split('\n') if l]
    linked = [int(l, 16) for l in open(os.path.join(dump, label, 'linked.txt')).read().split('\n') if l]
    m = session(inst, objects, pristine)
    bad_loads = [s for s in loads if m.load(inst, s) != 1]
    count = m.u32(OBJ_FILE_INFO_COUNT + 4 * inst)
    order = [to_port(m.u32(OBJ_FILE_INFO + inst * 0x4e20 + 0x28 * i)) for i in range(count)]
    print('%s: %d scripts loaded (%d did not return 1), gObjFileInfoCount %d (port %d), order %s' % (
        label, len(loads), len(bad_loads), count, len(linked), 'equal' if order == linked else 'DIFFERENT'))
    lengths = {addr: length for _, addr, length in objects}
    names = {addr: name for name, addr, _ in objects}
    differ = 0
    for addr in linked:
        port = open(os.path.join(dump, label, '%08x.bin' % addr), 'rb').read()
        emu = bytearray(m.uc.mem_read(to_emu(addr), lengths[addr]))
        for s in pointer_slots(pristine[names[addr]]):
            v = struct.unpack_from('<I', emu, s)[0]
            struct.pack_into('<I', emu, s, to_port(v))
        if bytes(emu) != port:
            differ += 1
            first = next(i for i in range(len(port)) if port[i] != emu[i])
            print('  %s (%08x): first difference at +%#x: port %s t6mp %s' % (
                names[addr], addr, first, port[first:first + 8].hex(), bytes(emu[first:first + 8]).hex()))
    print('%s: %d linked objects compared, %d differ' % (label, len(linked), differ))
    canonical = [m.cstr(m.u32(CANONICAL_TABLE + 4 * i)) for i in range(1, m.u32(CANONICAL_COUNT))]
    port_canonical = open(os.path.join(dump, label, 'canonical.txt'), encoding='latin1').read().split('\n')[:-1]
    print('%s: canonical string table %d entries (port %d), %s' % (
        label, len(canonical), len(port_canonical), 'equal' if canonical == port_canonical else 'DIFFERENT'))
    # Each object the port could not link, alone in a fresh session: the Com_Error text.
    fatal_differ = 0
    lines = [l for l in open(os.path.join(dump, label, 'fatal.txt'), encoding='latin1').read().split('\n') if l]
    for line in lines:
        script, text = line.split('\t', 1)
        text = text.replace('\\n', '\n').replace('\\\\', '\\')
        one = session(inst, objects, pristine)
        try:
            one.load(inst, script)
            got = '(linked)'
        except ComError as e:
            got = str(e)
        if got != text:
            fatal_differ += 1
            print('  %s: t6mp Com_Error %r, port %r' % (script, got, text))
    print('%s: %d objects that cannot link, %d Com_Error texts differ' % (label, len(lines), fatal_differ))
    return not bad_loads and order == linked and differ == 0 and canonical == port_canonical and fatal_differ == 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('dump')
    ap.add_argument('pristine')
    ap.add_argument('standin')
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    objects = []
    for line in open(os.path.join(a.dump, 'objects.txt')).read().split('\n'):
        if line:
            name, addr, length = line.split(' ')
            objects.append((name, int(addr, 16), int(length)))
    pristine = {}
    for name, addr, length in objects:
        path = a.standin if addr >= STANDIN_PORT else os.path.join(a.pristine, name.replace('/', os.sep))
        pristine[name] = open(path, 'rb').read()
        if len(pristine[name]) != length:
            raise SystemExit('%s: %d bytes, the port loaded %d' % (name, len(pristine[name]), length))
    ok = run(0, a.dump, objects, pristine) & run(1, a.dump, objects, pristine)
    print('gsc link oracle: ' + ('t6mp and the port link identically' if ok else 'DIFFERENCES'))
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
