#!/usr/bin/env python3
"""
Oracle for the GSC VM lane A (Docs/T6GscVmContract.md): runs t6mp's own script memory tree and script string code in
unicorn and prints the results of a fixed workload, which `T6ContentTests gsc-strings` reproduces with the C# port and
compares (the expected values are pinned in GscStringsCommand.cs).

Workload (identical in both): MT_Init (00579780), then 600 steps of an LCG (x = x * 1103515245 + 12345 mod 2^31) —
free a live block (MT_FreeIndex 0043f0d0) when x is even, else allocate MT_AllocIndex(n, 0) for
n = 1 + (x >> 8) % 0x800 (every 64th step n = 1 + (x >> 8) % 0x8000) — then free everything left in allocation order. Then SL_Init (0061a670),
GScr_LoadConsts (00565f30), and 400 LCG steps over a pool of 97 generated strings: intern one
(SL_GetStringOfSize 00608260, user 0 / 1 / 4 by step, type 0), or release one reference of a live one (the inline
`lock xadd -1` + 00536580 at 0), printing each result.

Third workload (api_workload, 300 LCG steps over 93 mixed-case / prefixed / path strings): SL_GetString 005e8b20,
SL_FindString 005c0680, SL_FindLowercaseString 00576560, SL_GetLowercaseString 00500d00, SL_ConvertToLowercase
005ff490, Scr_SetString 0045c740, Scr_SetStringFromCharString 0048b660, Scr_SetStringLiveUpdateSafe 005697d0,
Scr_CreateCanonicalFilename 006e2a00, SL_GetStringForInt 004b6190, SL_GetStringForFloat 00573d00,
SL_GetStringForVector 00622320, SL_TransferRefToUser 00440840 and the release, then SL_TransferSystem(4, 8) 004aff00
and SL_ShutdownSystem(2) 00704440; printed: the step results, the eight string slots, the node array, the hash table.

Printed: the MT step results, sha1 of the node array (02c22f80, 0x180000 bytes) and head (02c22a80, 34 bytes) after
the MT workload; the string results and sha1 of the node array, hashTable (00d6fd80 -> 0xc000 * 8 bytes) and scr_const
(024e5588, 728 * 2 bytes) after the string workload.

Usage: python Tools/gsc_strings_oracle.py [--t6mp PATH]
"""
import argparse
import hashlib
import os
import struct
import sys

from unicorn import Uc, UC_ARCH_X86, UC_MODE_32, UC_HOOK_CODE
from unicorn.x86_const import (UC_X86_REG_EAX, UC_X86_REG_ECX, UC_X86_REG_EDX, UC_X86_REG_ESP, UC_X86_REG_EIP,
                               UC_X86_REG_GDTR, UC_X86_REG_SS, UC_X86_REG_DS, UC_X86_REG_ES, UC_X86_REG_FS)

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402

STACK, STACK_SIZE = 0x20000000, 0x100000
SCRATCH = 0x21000000
HEAP = 0x22000000
FLS_STUB = 0x7fe00000 + 0xff000
SPRINTF = 0xa73d89


def msvc_g(d):
    """MSVC printf("%g"): Python's correctly rounded %g with the exponent widened to three digits."""
    s = '%g' % d
    if 'e' in s:
        mant, exp = s.split('e')
        s = '%se%s%03d' % (mant, exp[0], int(exp[1:]))
    return s


def _heap_alloc(m, arg):
    a = m.alloc(arg(2))
    m.uc.mem_write(a, b'\0' * arg(2))
    return a


# name: (stdcall argument count, model or None for "return 0")
IMPORT_MODEL = {
    'GetLastError': (0, None), 'SetLastError': (1, None),
    # The CRT's _getptd_noexit reads its FlsGetValue pointer from a TLS slot: every slot answers the stub below, which
    # hands out one zeroed per-thread data block (_tiddata): the locale code then falls back to the global locale.
    'TlsGetValue': (1, lambda m, arg: m.tls.get(arg(0), FLS_STUB)),
    '<FlsGetValue>': (1, lambda m, arg: m.ptd()),
    'TlsSetValue': (2, lambda m, arg: m.tls.__setitem__(arg(0), arg(1)) or 1),
    'FlsGetValue': (1, lambda m, arg: m.tls.get(0x1000 + arg(0), 0)),
    'FlsSetValue': (2, lambda m, arg: m.tls.__setitem__(0x1000 + arg(0), arg(1)) or 1),
    'GetCurrentThreadId': (0, lambda m, arg: 1), 'GetCurrentThread': (0, lambda m, arg: 0xfffffffe),
    'EncodePointer': (1, lambda m, arg: arg(0)), 'DecodePointer': (1, lambda m, arg: arg(0)),
    'GetProcessHeap': (0, lambda m, arg: 1), 'HeapAlloc': (3, _heap_alloc), 'HeapFree': (3, lambda m, arg: 1),
    'EnterCriticalSection': (1, None), 'LeaveCriticalSection': (1, None),
}
RET = 0x7ff0f000
ENTER_CS, LEAVE_CS = 0x453100, 0x524a70
LOAD_CONSTS_TAIL = 0x668770
NODES, HEAD, HASH_PTR, SCR_CONST = 0x2c22f80, 0x2c22a80, 0xd6fd80, 0x24e5588


class Machine:
    def __init__(self):
        img, base = t6mp_image.IMG, t6mp_image.BASE
        self.uc = uc = Uc(UC_ARCH_X86, UC_MODE_32)
        size = (len(img) + 0xfff) & ~0xfff
        uc.mem_map(base, size)
        uc.mem_write(base, bytes(img))
        uc.mem_map(STACK, STACK_SIZE)
        uc.mem_map(SCRATCH, 0x100000)
        uc.mem_map(RET, 0x1000)
        # A TEB behind FS (the CRT's SEH frames and TLS reads) through a flat GDT, as dvar_catalog.t6mp_emu does.
        teb, gdt = 0x7ff00000, 0x7ff08000
        uc.mem_map(teb, 0xe000)
        uc.mem_write(teb, struct.pack('<I', 0xffffffff))
        uc.mem_write(teb + 0x18, struct.pack('<I', teb))

        def entry(base, limit, access, flags):
            return struct.pack('<Q', (limit & 0xffff) | ((base & 0xffffff) << 16) | (access << 40) |
                               (((limit >> 16) & 0xf) << 48) | (flags << 52) | (((base >> 24) & 0xff) << 56))
        uc.mem_write(gdt + 24, entry(0, 0xfffff, 0x93, 0xc))
        uc.mem_write(gdt + 32, entry(teb, 0xfff, 0x93, 0x4))
        uc.reg_write(UC_X86_REG_GDTR, (0, gdt, 127, 0))
        for r in (UC_X86_REG_SS, UC_X86_REG_DS, UC_X86_REG_ES):
            uc.reg_write(r, 24)
        uc.reg_write(UC_X86_REG_FS, 32)
        uc.hook_add(UC_HOOK_CODE, self._hook, begin=ENTER_CS, end=ENTER_CS)
        uc.hook_add(UC_HOOK_CODE, self._hook, begin=LEAVE_CS, end=LEAVE_CS)
        uc.hook_add(UC_HOOK_CODE, self._hook, begin=LOAD_CONSTS_TAIL, end=LOAD_CONSTS_TAIL)
        # The Win32 imports the statically linked CRT reaches (sprintf's per-thread data, its locale): every IAT slot
        # points at a fake address (t6mp_image.IMPORTS); a minimal stdcall model answers them.
        uc.mem_map(t6mp_image.IMPBASE, 0x100000)
        uc.hook_add(UC_HOOK_CODE, self._import, begin=t6mp_image.IMPBASE, end=t6mp_image.IMPBASE + 0xfffff)
        # sprintf (00a73d89): the statically linked CRT's float conversion is not initialised in a bare image (its
        # table still points at _fptrap, R6002), so the two formats the string code uses ("%g", "(%g, %g, %g)") are
        # formatted here the MSVC way (six significant digits, three-digit exponent). This checks the SL wrappers
        # (buffer, length, MT type, interning); the digits themselves are the transcribed VS2010 CRT's
        # (Hks/HksLibCrt.cs, verified with the HKS port).
        uc.hook_add(UC_HOOK_CODE, self._sprintf, begin=SPRINTF, end=SPRINTF)
        uc.mem_map(HEAP, 0x400000)
        self.heap = HEAP
        self.tls = {}

    def _hook(self, uc, address, size, user):
        # Sys_Enter/LeaveCriticalSection (cdecl, the caller pops) and GScr_LoadConsts' tail call: return at once.
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret = struct.unpack('<I', uc.mem_read(esp, 4))[0]
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def _import(self, uc, address, size, user):
        name = '<FlsGetValue>' if address == FLS_STUB else t6mp_image.IMPORTS.get(address)
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret = struct.unpack('<I', uc.mem_read(esp, 4))[0]
        arg = lambda i: struct.unpack('<I', uc.mem_read(esp + 4 + 4 * i, 4))[0]
        if name not in IMPORT_MODEL:
            raise RuntimeError('unmodelled import %s' % name)
        nargs, fn = IMPORT_MODEL[name]
        result = fn(self, arg) if fn else 0
        uc.reg_write(UC_X86_REG_EAX, result & 0xffffffff)
        uc.reg_write(UC_X86_REG_ESP, esp + 4 + 4 * nargs)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def _sprintf(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret, buf, fmt = struct.unpack('<III', uc.mem_read(esp, 12))
        text = t6mp_image.image_cstr(fmt)
        doubles = struct.unpack('<3d', uc.mem_read(esp + 12, 24))
        if text == b'%g':
            out = msvc_g(doubles[0])
        elif text == b'(%g, %g, %g)':
            out = '(%s, %s, %s)' % tuple(msvc_g(d) for d in doubles)
        else:
            raise RuntimeError('sprintf format %r' % text)
        uc.mem_write(buf, out.encode('ascii') + bytes(1))
        uc.reg_write(UC_X86_REG_EAX, len(out))
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def ptd(self):
        if not hasattr(self, '_ptd'):
            self._ptd = self.alloc(0x400)
            self.uc.mem_write(self._ptd, bytes(0x400))
        return self._ptd

    def alloc(self, n):
        a = self.heap
        self.heap += (n + 15) & ~15
        return a

    def call(self, fn, args=(), eax=None, ecx=None, edx=None):
        uc = self.uc
        esp = STACK + STACK_SIZE - 0x100
        for a in reversed(args):
            esp -= 4
            uc.mem_write(esp, struct.pack('<I', a & 0xffffffff))
        esp -= 4
        uc.mem_write(esp, struct.pack('<I', RET))
        uc.reg_write(UC_X86_REG_ESP, esp)
        for reg, v in ((UC_X86_REG_EAX, eax), (UC_X86_REG_ECX, ecx), (UC_X86_REG_EDX, edx)):
            if v is not None:
                uc.reg_write(reg, v & 0xffffffff)
        uc.emu_start(fn, RET)
        return uc.reg_read(UC_X86_REG_EAX)

    def u32(self, a):
        return struct.unpack('<I', self.uc.mem_read(a, 4))[0]

    def sha1(self, a, n):
        return hashlib.sha1(bytes(self.uc.mem_read(a, n))).hexdigest()


class Lcg:
    def __init__(self, seed):
        self.x = seed

    def next(self):
        self.x = (self.x * 1103515245 + 12345) & 0x7fffffff
        return self.x


def strings_pool():
    pool = []
    for i in range(97):
        pool.append(('str_%d_%s' % (i, 'x' * (i % 13))).encode() + (b'_long' * (i % 3)))
    pool.append(b'active')      # already a constant
    pool.append(b'')
    return pool


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    m = Machine()

    m.call(0x579780)                                      # MT_Init
    rng, live, results = Lcg(12345), [], []
    for step in range(600):
        x = rng.next()
        if live and (x & 1) == 0:
            node, n = live.pop((x >> 4) % len(live))
            m.call(0x43f0d0, (node, n))                   # MT_FreeIndex(nodeNum, numBytes)
            results.append('F%d' % node)
        else:
            n = 1 + (x >> 8) % (0x8000 if step % 64 == 63 else 0x800)
            node = m.call(0x586400, (n, 0)) & 0xffff      # MT_AllocIndex(numBytes, type)
            live.append((node, n))
            results.append('A%d' % node)
    for node, n in live:
        m.call(0x43f0d0, (node, n))
    print('mt', hashlib.sha1(' '.join(results).encode()).hexdigest(), m.sha1(NODES, 0x180000), m.sha1(HEAD, 34))

    m.call(0x61a670)                                      # SL_Init (MT_Init inside)
    m.call(0x565f30)                                      # GScr_LoadConsts
    table = m.u32(HASH_PTR)
    print('consts', m.sha1(SCR_CONST, 728 * 2), m.sha1(table, 0xc000 * 8), m.sha1(NODES, 0x180000))
    pool, refs, results = strings_pool(), {}, []
    rng = Lcg(777)
    for step in range(400):
        x = rng.next()
        s = pool[(x >> 5) % len(pool)]
        if refs.get(s) and (x & 7) < 3:
            value = refs[s].pop()
            ref = NODES + value * 0x18
            data = (m.u32(ref) - 1) & 0xffffffff
            m.uc.mem_write(ref, struct.pack('<I', data))
            if data & 0xffff == 0:
                m.call(0x536580, (value, ref))            # the length read + SL_FreeString
            results.append('R%d' % value)
        else:
            user = (0, 1, 4)[step % 3]
            m.uc.mem_write(SCRATCH, s + b'\0')
            value = m.call(0x608260, (SCRATCH, user, len(s) + 1, 0)) & 0xffff
            refs.setdefault(s, []).append(value)
            results.append('G%d' % value)
    print('sl', hashlib.sha1(' '.join(results).encode()).hexdigest(), m.sha1(NODES, 0x180000),
          m.sha1(table, 0xc000 * 8), m.sha1(SCR_CONST, 728 * 2))
    api_workload(m, table)


def api_pool():
    pool = []
    for i in range(31):
        pool.append(b'MixedCase_%d' % i)
        pool.append(b'pf_gun_%d' % i if i % 2 else b'me_anim_%d' % i)
        pool.append(b'Maps\\MP\\Script_%d.GSC' % i if i % 3 else b'//lead//sep\\x%d' % i)
    return pool


def api_workload(m, table):
    """The rest of the string API over a third LCG workload (see T6ContentTests gsc-strings)."""
    slots = SCRATCH + 0x1000
    vec = SCRATCH + 0x2000
    m.uc.mem_write(slots, b'\0' * 16)
    pool, held, results = api_pool(), [], []
    rng = Lcg(4242)

    def put(s):
        m.uc.mem_write(SCRATCH, s + b'\0')
        return SCRATCH

    def release(value):
        ref = NODES + value * 0x18
        data = (m.u32(ref) - 1) & 0xffffffff
        m.uc.mem_write(ref, struct.pack('<I', data))
        if data & 0xffff == 0:
            m.call(0x536580, (value, ref))

    for step in range(300):
        x = rng.next()
        op = x % 14
        s = pool[(x >> 6) % len(pool)]
        k = (x >> 4) & 7
        if op == 0:
            v = m.call(0x5e8b20, (put(s), 0, 0xe)) & 0xffff               # SL_GetString
            held.append(v)
        elif op == 1:
            v = m.call(0x5c0680, (put(s),)) & 0xffff                      # SL_FindString
        elif op == 2:
            v = m.call(0x576560, (put(s),)) & 0xffff                      # SL_FindLowercaseString
        elif op == 3:
            v = m.call(0x500d00, (put(s), 0, 6)) & 0xffff                 # SL_GetLowercaseString
            held.append(v)
        elif op == 4:
            if not held:
                results.append('N')
                continue
            old = held.pop((x >> 9) % len(held))
            v = m.call(0x5ff490, (old, 0, 6)) & 0xffff                    # SL_ConvertToLowercase
            held.append(v)
        elif op == 5:
            src = held[(x >> 9) % len(held)] if held else 0
            m.call(0x45c740, (slots + 2 * k, src))                        # Scr_SetString
            v = struct.unpack('<H', m.uc.mem_read(slots + 2 * k, 2))[0]
        elif op == 6:
            m.call(0x48b660, (slots + 2 * k, put(s)))                     # Scr_SetStringFromCharString
            v = struct.unpack('<H', m.uc.mem_read(slots + 2 * k, 2))[0]
        elif op == 7:
            m.call(0x5697d0, (slots + 2 * k, put(s)))                     # Scr_SetStringLiveUpdateSafe
            v = struct.unpack('<H', m.uc.mem_read(slots + 2 * k, 2))[0]
        elif op == 8:
            v = m.call(0x6e2a00, (put(s),)) & 0xffff                      # Scr_CreateCanonicalFilename
            held.append(v)
        elif op == 9:
            v = m.call(0x4b6190, (((x - 0x40000000) & 0xffffffff),)) & 0xffff   # SL_GetStringForInt
            held.append(v)
        elif op == 10:
            f = struct.unpack('<I', struct.pack('<f', ((x % 20000) - 10000) / 7.0))[0]
            v = m.call(0x573d00, (f,)) & 0xffff                           # SL_GetStringForFloat
            held.append(v)
        elif op == 11:
            m.uc.mem_write(vec, struct.pack('<3f', (x % 1000) / 3.0, -(x % 777) * 1.5, (x % 13) * 1e6))
            v = m.call(0x622320, (vec,)) & 0xffff                         # SL_GetStringForVector
            held.append(v)
        elif op == 12:
            if not held:
                results.append('N')
                continue
            v = held.pop((x >> 9) % len(held))
            m.call(0x440840, (v, 2))                                      # SL_TransferRefToUser
        else:
            if not held:
                results.append('N')
                continue
            v = held.pop((x >> 9) % len(held))
            release(v)
        results.append('%d:%d' % (op, v))
    m.call(0x4aff00, (4, 8))                                              # SL_TransferSystem
    m.call(0x704440, (2,))                                                # SL_ShutdownSystem
    print('api', hashlib.sha1(' '.join(results).encode()).hexdigest(), m.sha1(slots, 16), m.sha1(NODES, 0x180000),
          m.sha1(table, 0xc000 * 8))


if __name__ == '__main__':
    main()
