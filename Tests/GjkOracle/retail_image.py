"""Isolated-function harness over the retail dedicated-server image (CoDMPServer_s_PC.exe).

Only individual functions are emulated (unicorn), never the game: the image is mapped, a caller
builds its arguments in scratch memory and calls one routine to its return. The x87 control word is
the CRT's _PC_53 default (__setdefaultprecision via _fpmath at startup) and MXCSR the Windows default.
"""
import os
import re
import struct

import pefile
from unicorn import Uc, UC_ARCH_X86, UC_MODE_32, UC_HOOK_CODE, UcError
from unicorn.x86_const import *

SERVER_DIR = os.environ.get('T6_SERVER_DIR', r'E:\GitHub\BlackOps2\Retail')
BASE = 0x400000
HEAP = 0x10000000
HEAP_SIZE = 0x04000000
STACK = 0x20000000
STACK_SIZE = 0x00100000
SENTINEL = 0x7ff0f000
TEB = 0x7ff00000


class RetailImage:
    def __init__(self):
        exe = os.path.join(SERVER_DIR, 'CoDMPServer_s_PC.exe')
        pe = pefile.PE(exe, fast_load=True)
        self.img = bytes(pe.get_memory_mapped_image())
        self.symbols = {}
        for line in open(os.path.join(SERVER_DIR, 'CoDMPServer_s_PC.map'), encoding='latin-1'):
            m = re.match(r'\s*[0-9a-f]{4}:[0-9a-f]{8}\s+(\S+)\s+([0-9a-f]{8})\s', line)
            if m:
                self.symbols.setdefault(m.group(1), int(m.group(2), 16))
        self.uc = Uc(UC_ARCH_X86, UC_MODE_32)
        self.uc.mem_map(BASE, (len(self.img) + 0xfff) & ~0xfff)
        self.uc.mem_write(BASE, self.img)
        self.uc.mem_map(HEAP, HEAP_SIZE)
        self.uc.mem_map(STACK - STACK_SIZE, STACK_SIZE * 2)
        self.uc.mem_map(TEB, 0x10000)
        self.uc.mem_write(TEB + 0x18, struct.pack('<I', TEB))
        self.uc.mem_write(SENTINEL, b'\xf4')
        # Flat 32-bit data/stack segment and an FS segment over the TEB (a zeroed GDT slot would make the
        # stack 16-bit).
        gdt = TEB + 0x8000

        def entry(base, limit, access, flags):
            return struct.pack('<Q', (limit & 0xffff) | ((base & 0xffffff) << 16) | (access << 40) |
                               (((limit >> 16) & 0xf) << 48) | (flags << 52) | (((base >> 24) & 0xff) << 56))
        self.uc.mem_write(gdt + 24, entry(0, 0xfffff, 0x93, 0xc))
        self.uc.mem_write(gdt + 32, entry(TEB, 0xfff, 0x93, 0x4))
        self.uc.reg_write(UC_X86_REG_GDTR, (0, gdt, 127, 0))
        for register in (UC_X86_REG_SS, UC_X86_REG_DS, UC_X86_REG_ES):
            self.uc.reg_write(register, 24)
        self.uc.reg_write(UC_X86_REG_FS, 32)
        self.heap = HEAP
        self.pristine_heap = HEAP

    def addr(self, name):
        return self.symbols[name]

    # ---- scratch memory -------------------------------------------------------------------
    def reset_heap(self):
        self.heap = self.pristine_heap

    def alloc(self, size, align=16):
        self.heap = (self.heap + align - 1) & ~(align - 1)
        a = self.heap
        self.heap += size
        if self.heap > HEAP + HEAP_SIZE:
            raise MemoryError('retail harness heap exhausted')
        self.uc.mem_write(a, b'\0' * size)
        return a

    def write(self, a, data): self.uc.mem_write(a, bytes(data))
    def read(self, a, n): return bytes(self.uc.mem_read(a, n))
    def w32(self, a, v): self.write(a, struct.pack('<I', v & 0xffffffff))
    def r32(self, a): return struct.unpack('<I', self.read(a, 4))[0]
    def wf(self, a, *values): self.write(a, struct.pack('<%df' % len(values), *values))
    def wfbits(self, a, *bits): self.write(a, struct.pack('<%dI' % len(bits), *bits))
    def rfbits(self, a, n=1): return list(struct.unpack('<%dI' % n, self.read(a, 4 * n)))

    # ---- calls ------------------------------------------------------------------------------
    def call(self, function, args=(), ecx=None, xmm=None, limit=50_000_000, regs=None):
        """Calls function with 32-bit stack arguments (cdecl / thiscall / callee-cleaned alike). regs maps
        register names ('eax', 'edx', 'esi', 'edi', 'ebx') to values for the custom register conventions."""
        uc = self.uc
        sp = STACK - 0x100
        for value in reversed(list(args)):
            sp -= 4
            uc.mem_write(sp, struct.pack('<I', value & 0xffffffff))
        sp -= 4
        uc.mem_write(sp, struct.pack('<I', SENTINEL))
        uc.reg_write(UC_X86_REG_ESP, sp)
        uc.reg_write(UC_X86_REG_EBP, STACK)
        if ecx is not None:
            uc.reg_write(UC_X86_REG_ECX, ecx)
        named = {'eax': UC_X86_REG_EAX, 'edx': UC_X86_REG_EDX, 'esi': UC_X86_REG_ESI, 'edi': UC_X86_REG_EDI,
                 'ebx': UC_X86_REG_EBX}
        for name, value in (regs or {}).items():
            uc.reg_write(named[name], value & 0xffffffff)
        uc.reg_write(UC_X86_REG_FPCW, 0x27f)
        uc.reg_write(UC_X86_REG_FPSW, 0)
        uc.reg_write(UC_X86_REG_FPTAG, 0xffff)
        uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)
        for index, value in (xmm or {}).items():
            uc.reg_write(UC_X86_REG_XMM0 + index, value)
        uc.emu_start(function, SENTINEL, count=limit)
        if uc.reg_read(UC_X86_REG_EIP) != SENTINEL:
            raise RuntimeError('retail call %#x did not return' % function)
        return uc.reg_read(UC_X86_REG_EAX)

    def xmm(self, index):
        return self.uc.reg_read(UC_X86_REG_XMM0 + index)
