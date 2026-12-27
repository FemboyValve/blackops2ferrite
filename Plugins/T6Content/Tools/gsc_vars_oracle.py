#!/usr/bin/env python3
"""
Oracle for the GSC VM lane B (Docs/T6GscVmContract.md, variables): runs t6mp's own variable code (cscr_variable and
the CIL variable functions) over its real pools in unicorn, drives a fixed LCG workload of object / array / entity /
operator steps, and prints one line per step plus sha1s of the retail pools. `T6ContentTests gsc-vars` runs the same
workload through the C# port (Gsc/GscVariable*.cs) and compares line by line (--oracle) or against the pinned digest.

Everything below the workload runs retail instructions: SL_Init / SL_GetStringOfSize / the string releases (lane A's
code, as retail), Scr_InitVariables and every variable function. Stood in (recorded, then return): Sys_Enter /
LeaveCriticalSection, PMem_AllocNamed (zeroed bump memory), Scr_Error 005bf5e0 / Scr_ParamError 00645aa0 / the
terminal error 006cfd90 (the message is printed as E:/P:/T: and the call returns, as a caller that does not longjmp),
Scr_CancelNotifyList 00419a10 (no notify lists exist in the workload; printed C:).

Pool hashes: objectVariableValue (0x8000 x 8), objectVariableChildren (0x8000 x 8), childVariableBucket (0x20000 x 4),
childVariableValue (0x40000 x 0x1c), lastAllocations / lastAllocation, the memory tree nodes and the string hash table.

Usage: python Tools/gsc_vars_oracle.py [--t6mp PATH] [--steps N]
"""
import argparse
import hashlib
import os
import struct
import sys

from unicorn import UC_HOOK_CODE
from unicorn.x86_const import (UC_X86_REG_EAX, UC_X86_REG_ECX, UC_X86_REG_EDX, UC_X86_REG_ESP, UC_X86_REG_EIP,
                               UC_X86_REG_ESI, UC_X86_REG_EDI, UC_X86_REG_EBX)

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_strings_oracle as so  # noqa: E402

NODES = 0x2c22f80
HASH_PTR = 0xd6fd80
VARGLOB = 0x2e1a100          # gScrVarGlob[0]: +0 objectVariableValue, +0x80 children, +0x100 bucket, +0x180 values
VARPUB = 0x2e1a500           # gScrVarPub[0] (0x54)
LAST_ALLOCATIONS, LAST_ALLOCATION = 0x2e1a5a8, 0x2e1a5b0
CLASSMAP = 0xd6ff60
PMEM = 0x4e59e0
STUBS = {0x5bf5e0: 'E', 0x645aa0: 'P', 0x6cfd90: 'T', 0x419a10: 'C',
         # the VM's stack pushes (lane D), recorded: Scr_AddValue, Scr_MakeArray, Scr_AddArray,
         # Scr_AddArrayStringIndexed, Scr_AddConstString, Scr_AddInt
         0x4783b0: 'V', 0x49e5e0: 'M', 0x502320: 'A', 0x6b3090: 'S', 0x66b740: 'K', 0x523b50: 'I'}
VA = 0x539660                # va: its per-thread buffers are unset in a bare image; formatted here (%s %d %u %x)
VA_BUFFER = 0x21080000

F = {
    'SL_Init': 0x61a670, 'SL_GetStringOfSize': 0x608260, 'Scr_InitVariables': 0x515480,
    'AllocVariable': 0x8f30e0, 'Scr_AllocArray': 0x6a4180, 'GetVariable': 0x6e98e0, 'FindVariable': 0x4eb3b0,
    'SetVariableValue': 0x581f90, 'RemoveVariable': 0x677f40, 'RemoveRefToObject': 0x45ca50,
    'RemoveRefToValue': 0x6edb20, 'Scr_EvalArrayRef': 0x6d2b00, 'ClearArray': 0x6fd320,
    'ArrayInsertVariable': 0x62be90, 'ArrayRemoveVariable': 0x5b7c10, 'IsInArray': 0x5265a0,
    'Scr_MakeValuePrimitive': 0x8f3960, 'Scr_GetArrayValue': 0x8f3450, 'Scr_NextArrayKey': 0x6280d0,
    'Scr_EvalEquality': 0x4de3a0, 'Scr_EvalLess': 0x40ac30, 'Scr_EvalGreater': 0x590350, 'Scr_EvalPlus': 0x6f4060,
    'Scr_EvalMinus': 0x6382a0, 'Scr_EvalMultiply': 0x476ab0, 'Scr_EvalDivide': 0x4c52e0,
    'Scr_EvalSizeValue': 0x5ed4c0, 'Scr_CastString': 0x4b8180, 'Scr_CastBool_NonInteger': 0x662690,
    'Scr_GetEntityId': 0x629da0, 'Scr_FreeEntityNum': 0x4a0c00, 'FindEntityId': 0x4c7e80,
    'Scr_FreeEntityList': 0x4014e0, 'Scr_AddArrayKeys': 0x6cc3c0, 'Scr_AddNextArrayKey': 0x41a2f0,
    'Scr_AddPrevArrayKey': 0x526ea0, 'ArrayCombine': 0x661d40, 'Scr_EvalArray': 0x704eb0, 'Scr_AllocVector': 0x8f31f0,
}


class Lcg(so.Lcg):
    pass


def key_pool():
    return [b'key_%d' % i if i % 4 else b'Name%d_x' % i for i in range(31)]


class VarMachine(so.Machine):
    def __init__(self):
        super().__init__()
        self.events = []
        self.pmem = 0x30000000
        self.uc.mem_map(self.pmem, 0x01000000)
        for a in list(STUBS) + [PMEM, VA]:
            self.uc.hook_add(UC_HOOK_CODE, self._stub, begin=a, end=a)

    def _stub(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret = struct.unpack('<I', uc.mem_read(esp, 4))[0]
        arg = lambda i: struct.unpack('<I', uc.mem_read(esp + 4 + 4 * i, 4))[0]
        result = 0
        if address == VA:
            fmt = self.cstr(arg(0))
            out, i, n = b'', 0, 1
            while i < len(fmt):
                c = fmt[i:i + 1]
                if c != b'%':
                    out += c
                    i += 1
                    continue
                f = fmt[i + 1:i + 2]
                i += 2
                if f == b'%':
                    out += b'%'
                    continue
                v = arg(n)
                n += 1
                if f == b's':
                    out += self.cstr(v) if v else b'(null)'
                elif f in (b'd', b'i'):
                    out += str(v - (1 << 32) if v & 0x80000000 else v).encode()
                elif f == b'u':
                    out += str(v).encode()
                elif f == b'x':
                    out += b'%x' % v
                else:
                    raise RuntimeError('va format %r' % f)
            self.uc.mem_write(VA_BUFFER, out + bytes(1))
            result = VA_BUFFER
        elif address == PMEM:
            size = arg(0)
            result = self.pmem
            self.pmem += (size + 0xfff) & ~0xfff
        else:
            tag = STUBS[address]
            if tag == 'C':
                self.events.append('C%d' % arg(1))
            elif tag == 'V':
                t, u = self.u32(arg(1)), self.u32(arg(1) + 4)
                if t == 4:
                    self.events.append('V4(%08x,%08x,%08x)' % struct.unpack('<3I', uc.mem_read(u, 12)))
                else:
                    self.events.append('V%d:%x' % (t, u))
            elif tag in 'MA':
                self.events.append(tag)
            elif tag in 'SKI':
                self.events.append('%s%x' % (tag, arg(1)))
            else:
                msg = arg(2) if tag == 'P' else arg(1)
                text = self.cstr(msg) if msg else b'(null)'
                self.events.append('%s:%s' % (tag, text.decode('latin1')))
        uc.reg_write(UC_X86_REG_EAX, result)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def cstr(self, a):
        out = b''
        while True:
            c = bytes(self.uc.mem_read(a, 1))
            if c == b'\0':
                return out
            out += c
            a += 1

    def call2(self, fn, args=(), **regs):
        uc = self.uc
        esp = so.STACK + so.STACK_SIZE - 0x100
        for a in reversed(args):
            esp -= 4
            uc.mem_write(esp, struct.pack('<I', a & 0xffffffff))
        esp -= 4
        uc.mem_write(esp, struct.pack('<I', so.RET))
        uc.reg_write(UC_X86_REG_ESP, esp)
        names = {'eax': UC_X86_REG_EAX, 'ecx': UC_X86_REG_ECX, 'edx': UC_X86_REG_EDX, 'esi': UC_X86_REG_ESI,
                 'edi': UC_X86_REG_EDI, 'ebx': UC_X86_REG_EBX}
        for k, v in regs.items():
            uc.reg_write(names[k], v & 0xffffffff)
        uc.emu_start(fn, so.RET)
        return uc.reg_read(UC_X86_REG_EAX), uc.reg_read(UC_X86_REG_EDX)

    def c(self, name, *args):
        return self.call2(F[name], args)[0]

    def w32(self, a, v):
        self.uc.mem_write(a, struct.pack('<I', v & 0xffffffff))

    def w16(self, a, v):
        self.uc.mem_write(a, struct.pack('<H', v & 0xffff))

    def u16(self, a):
        return struct.unpack('<H', self.uc.mem_read(a, 2))[0]


class Oracle:
    """The workload over t6mp (the C# twin: GscVarsCommand.Workload)."""

    def __init__(self, m):
        self.m = m
        self.obj = m.u32(VARGLOB)
        self.children = m.u32(VARGLOB + 0x80)
        self.bucket = m.u32(VARGLOB + 0x100)
        self.values = m.u32(VARGLOB + 0x180)
        self.slot = [so.SCRATCH + 0x3000 + 8 * i for i in range(8)]
        self.text = so.SCRATCH + 0x4000

    # ---- pool access ----
    def w(self, id):
        return self.m.u32(self.obj + id * 8 + 4)

    def refcount(self, id):
        return self.m.u16(self.obj + id * 8)

    def addref(self, id):
        self.m.w16(self.obj + id * 8, self.refcount(id) + 1)

    def first(self, id):
        return self.m.u32(self.children + id * 8)

    def last(self, id):
        return self.m.u32(self.children + id * 8 + 4)

    def child(self, idx, off):
        return self.m.u32(self.values + idx * 0x1c + off)

    def ctype(self, idx):
        return bytes(self.m.uc.mem_read(self.values + idx * 0x1c + 0xc, 1))[0]

    def name(self, idx):
        return self.m.u16(self.values + idx * 0x1c + 0x10) << 8 | bytes(self.m.uc.mem_read(self.values + idx * 0x1c + 0xd, 1))[0]

    # ---- values ----
    def string(self, s):
        self.m.uc.mem_write(self.text, s + b'\0')
        return self.m.c('SL_GetStringOfSize', self.text, 0, len(s) + 1, 0xf) & 0xffff

    def vector(self, x, y, z):
        v = self.m.c('Scr_AllocVector')
        self.m.uc.mem_write(v, struct.pack('<3f', x, y, z))
        return v

    def put(self, i, value):
        self.m.w32(self.slot[i], value[0])
        self.m.w32(self.slot[i] + 4, value[1])
        return self.slot[i]

    def get(self, i):
        return (self.m.u32(self.slot[i]), self.m.u32(self.slot[i] + 4))

    def show(self, value):
        t, u = value
        if t == 0:
            return '0'          # an undefined value's u is stale (e.g. a released vector's address)
        if t == 4:
            return '4(%08x,%08x,%08x)' % struct.unpack('<3I', self.m.uc.mem_read(u, 12))
        if t in (2, 3):
            return '%d"%s"' % (t, self.m.cstr(NODES + u * 0x18 + 4).decode('latin1') if u else '<null>')
        return '%d:%x' % (t, u)

    def release(self, value):
        self.m.c('RemoveRefToValue', 0, value[0], value[1])

    def hashes(self):
        m = self.m
        h = hashlib.sha1()
        for a, n in ((self.obj, 0x40000), (self.children, 0x40000), (self.bucket, 0x80000), (self.values, 0x700000)):
            h.update(bytes(m.uc.mem_read(a, n)))
        h.update(struct.pack('<IH', m.u32(LAST_ALLOCATIONS), m.u16(LAST_ALLOCATION)))
        pools = h.hexdigest()
        return '%s %s %s' % (pools, m.sha1(NODES, 0x180000), m.sha1(m.u32(HASH_PTR), 0xc000 * 8))


def run(m, steps, out):
    m.c('SL_Init')
    m.c('Scr_InitVariables', 0)
    o = Oracle(m)
    m.uc.mem_write(VARPUB + 0x30, b'\1')                  # bInited
    cm = m.u32(CLASSMAP)
    if cm == 0:
        cm = m.alloc(0x60)
        m.uc.mem_write(cm, bytes(0x60))
        m.w32(CLASSMAP, cm)
    m.w32(cm + 4, m.c('Scr_AllocArray', 0))              # entArrayId, then id (t6mp 00467a90's order)
    m.w32(cm + 0, m.c('Scr_AllocArray', 0))
    Workload(o, steps, out).run()


# The step mix: draw() % 20 picks the operation (arrays and sets weighted up).
OPS = [0, 0, 1, 2, 2, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 13, 14, 15, 16, 17]


class Workload:
    """Shared shape with GscVarsCommand.Workload: every rng draw and every call in the same order."""

    def __init__(self, o, steps, out):
        self.o, self.m, self.steps, self.out = o, o.m, steps, out
        self.rng = Lcg(20260926)
        self.owned = []          # (id, isArray): each holds one reference
        self.keys = key_pool()

    def draw(self):
        return self.rng.next() >> 8

    def make_value(self):
        x = self.draw()
        kind = x % 7
        o = self.o
        if kind == 0:
            return (7, ((x >> 3) % 100 - 50) & 0xffffffff)
        if kind == 1:
            return (6, struct.unpack('<I', struct.pack('<f', ((x >> 3) % 2001 - 1000) / 8.0))[0])
        if kind == 2:
            return (2, o.string(self.keys[(x >> 3) % len(self.keys)]))
        if kind == 3:
            return (4, o.vector(((x >> 3) % 5) * 0.5, ((x >> 6) % 7) - 3.0, ((x >> 9) % 3) * 0.25))
        if kind == 4 and self.owned:
            id = self.owned[(x >> 3) % len(self.owned)][0]
            o.addref(id)
            return (1, id)
        if kind == 5:
            return (0, 0)
        return (7, (x >> 3) % 4)

    def pick(self, arrays_only):
        pool = [e for e in self.owned if e[1]] if arrays_only else self.owned
        if not pool:
            return None
        return pool[self.draw() % len(pool)][0]

    def nth_child(self, parent):
        n, c = 0, self.o.first(parent)
        while c:
            n += 1
            c = self.o.child(c, 0x14)
        if n == 0:
            return 0
        k = self.draw() % n
        c = self.o.first(parent)
        for _ in range(k):
            c = self.o.child(c, 0x14)
        return c

    def cyclic(self, a, path=None):
        """Whether an array reaches itself through nested arrays (Scr_MakeValuePrimitive / CopyArray would recurse
        forever: retail overflows its stack). The workload skips those."""
        o = self.o
        path = path or []
        if a in path:
            return True
        path.append(a)
        c = o.first(a)
        while c:
            if o.ctype(c) == 1:
                v = o.child(c, 0)
                if (o.w(v) & 0x7f) == 0x15 and self.cyclic(v, path):
                    return True
            c = o.child(c, 0x14)
        path.pop()
        return False

    def emit(self, step, text):
        ev = ' '.join(self.m.events)
        self.m.events.clear()
        self.out.append('%d %s%s' % (step, text, (' | ' + ev) if ev else ''))

    def run(self):
        o, m = self.o, self.m
        for step in range(self.steps):
            x = self.draw()
            op = OPS[x % len(OPS)]
            x //= len(OPS)
            text = self.step(op, x)
            self.emit(step, '%d %s' % (op, text))
            if step % 50 == 49:
                self.out.append('hash %d %s' % (step, o.hashes()))
        self.out.append('final %s' % o.hashes())
        # Exhaustion: one array filled with int keys until the terminal error (t6mp's child free list only links ids
        # below 0x10000: Scr_InitChildVariables writes its links from 16-bit counters).
        a = m.c('Scr_AllocArray', 0)
        n = 0
        while not m.events:
            m.c('GetVariable', 0, a, (n + 0x800000) & 0xffffff)
            n += 1
        self.out.append('exhausted after %d children: %s' % (n, ' '.join(m.events)))

    def step(self, op, x):
        o, m = self.o, self.m
        if op == 0:
            id = m.c('Scr_AllocArray', 0)
            self.owned.append((id, True))
            return 'array %d' % id
        if op == 1:
            id, _ = m.call2(F['AllocVariable'], (0, o.slot[7]))
            id = m.u32(o.slot[7])
            m.w32(o.obj + id * 8 + 4, 0x12)
            m.w16(o.obj + id * 8, 0)
            self.owned.append((id, False))
            return 'struct %d' % id
        if op in (2, 3):
            parent = self.pick(False)
            if parent is None:
                return '-'
            isArray = (o.w(parent) & 0x7f) == 0x15
            y = self.draw()
            temp = None
            if isArray and y % 3 == 0:
                name = ((y >> 2) % 12 + 0x800000) & 0xffffff
            elif isArray and y % 3 == 1 and self.owned:
                name = 0x10000 + self.owned[(y >> 2) % len(self.owned)][0]
            else:
                temp = o.string(self.keys[(y >> 2) % len(self.keys)])
                name = temp
            idx = m.c('GetVariable', 0, parent, name)
            if temp is not None:
                o.release((2, temp))
            value = self.make_value()
            m.c('SetVariableValue', 0, idx, o.put(0, value))
            return 'set %d %x -> %d %s' % (parent, name, idx, o.show(value))
        if op == 4:
            parent = self.pick(False)
            if parent is None:
                return '-'
            c = self.nth_child(parent)
            if c == 0:
                return 'empty'
            name = o.name(c)
            m.c('RemoveVariable', 0, parent, name)
            return 'remove %d %x' % (parent, name)
        if op == 5:
            if not self.owned:
                return '-'
            id, _ = self.owned.pop(self.draw() % len(self.owned))
            m.c('RemoveRefToObject', 0, id)
            return 'release %d' % id
        if op in (6, 7):
            parent = self.pick(True)
            if parent is None:
                return '-'
            c = self.nth_child(parent)
            if c == 0:
                return 'empty'
            if o.ctype(c) == 1 and (o.w(o.child(c, 0)) & 0x7f) == 0x15 and self.cyclic(o.child(c, 0)):
                return 'cyclic'
            if op == 6:
                r = m.c('Scr_EvalArrayRef', 0, c)
                return 'ref %d -> %d' % (c, r)
            y = self.draw()
            if y & 1:
                index = (7, (y >> 1) % 14)
            else:
                index = (2, o.string(self.keys[(y >> 1) % len(self.keys)]))
            m.c('ClearArray', 0, c, o.put(1, index))
            return 'clear %d %s' % (c, o.show(index) if index[0] == 7 else 'str')
        if op == 16:
            a = self.pick(True)
            if a is None:
                return '-'
            m.c('Scr_AddArrayKeys', 0, a)
            c = o.last(a)
            if c:
                key = m.call2(F['Scr_GetArrayValue'], (), eax=0, ecx=c)
                m.c('Scr_AddNextArrayKey', 0, a, o.put(3, key))
                m.c('Scr_AddPrevArrayKey', 0, a, o.put(3, key))
            return 'arraykeys %d' % a
        if op == 17:
            a1 = self.pick(True)
            if a1 is None:
                return '-'
            a2 = self.pick(True)
            y = self.draw()
            m.c('ArrayCombine', 0, a1, a2, y & 1, (y >> 1) & 1)
            return 'combine %d %d %d %d' % (a1, a2, y & 1, (y >> 1) & 1)
        if op in (8, 9, 10, 11, 12, 15):
            a = self.pick(True)
            if a is None:
                return '-'
            if op == 8:
                size = m.u16(o.obj + a * 8 + 2)
                index = self.draw() % (size + 3)
                value = self.make_value()
                m.c('ArrayInsertVariable', 0, a, index, o.put(0, value))
                o.release(value)
                return 'insert %d %d %s' % (a, index, o.show(value) if value[0] != 2 else 'str')
            if op == 9:
                value = self.make_value()
                preserve = self.draw() & 1
                m.c('ArrayRemoveVariable', 0, a, o.put(0, value), preserve)
                shown = o.show(value) if value[0] not in (2, 4) else str(value[0])
                o.release(value)
                return 'aremove %d %s %d' % (a, shown, preserve)
            if op == 10:
                value = self.make_value()
                r = m.c('IsInArray', 0, a, o.put(0, value)) & 0xff
                shown = o.show(value) if value[0] not in (2, 4) else str(value[0])
                o.release(value)
                return 'isin %d %s %d' % (a, shown, r)
            if op == 11:
                if self.cyclic(a):
                    return 'cyclic'
                r = m.c('Scr_MakeValuePrimitive', 0, a)
                return 'primitive %d %d' % (a, r)
            if op == 12:
                keys = []
                c = o.last(a)
                while c:
                    t, u = m.call2(F['Scr_GetArrayValue'], (), eax=0, ecx=c)
                    keys.append('%d:%x' % (t, u))
                    c = o.child(c, 0x18)
                text = 'keys %d [%s]' % (a, ' '.join(keys))
                c = o.last(a)
                if c:
                    t, u = m.call2(F['Scr_GetArrayValue'], (), eax=0, ecx=c)
                    o.put(2, (0, 0))
                    m.c('Scr_NextArrayKey', o.slot[2], 0, a, o.put(3, (t, u)))
                    text += ' next %s' % o.show(o.get(2))
                return text
            # op 15: Scr_EvalArray
            o.addref(a)
            y = self.draw()
            index = (7, (y >> 1) % 14) if y & 1 else (2, o.string(self.keys[(y >> 1) % len(self.keys)]))
            m.c('Scr_EvalArray', 0, o.put(0, (1, a)), o.put(1, index))
            r = o.get(1)
            text = 'eval %d -> %s' % (a, o.show(r))
            o.release(r)
            return text
        if op == 13:
            a = self.make_value()
            b = self.make_value()
            kind = self.draw() % 10
            names = ['Scr_EvalEquality', 'Scr_EvalLess', 'Scr_EvalGreater', 'Scr_EvalPlus', 'Scr_EvalMinus',
                     'Scr_EvalMultiply', 'Scr_EvalDivide', 'Scr_EvalSizeValue', 'Scr_CastString',
                     'Scr_CastBool_NonInteger']
            sa, sb = o.show(a), o.show(b)
            pa, pb = o.put(0, a), o.put(1, b)
            if kind < 7:
                m.c(names[kind], 0, pa, pb)
            else:
                m.c(names[kind], 0, pa)
                o.release(b)
            ra = o.get(0)
            text = 'op %d %s %s -> %s' % (kind, sa, sb, o.show(ra))
            o.release(ra)
            return text
        if op == 14:
            e = (x >> 8) % 24
            sub = (x >> 13) % 4
            if sub == 0:
                id = m.c('Scr_GetEntityId', 0, e, 0, 0)
                target = self.pick(True)
                if target is not None:
                    idx = m.c('GetVariable', 0, target, (100 + e + 0x800000) & 0xffffff)
                    o.addref(id)
                    m.c('SetVariableValue', 0, idx, o.put(0, (1, id)))
                return 'entity %d -> %d in %s' % (e, id, target)
            if sub == 1:
                m.c('Scr_FreeEntityNum', 0, e, 0)
                return 'freeent %d' % e
            if sub == 2:
                return 'findent %d -> %d' % (e, m.c('FindEntityId', 0, e, 0, 0))
            m.c('Scr_FreeEntityList', 0)
            return 'freelist'
        return '?'


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    ap.add_argument('--steps', type=int, default=3000)
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    m = VarMachine()
    out = []
    run(m, a.steps, out)
    sys.stdout.write('\n'.join(out) + '\n')


if __name__ == '__main__':
    main()
