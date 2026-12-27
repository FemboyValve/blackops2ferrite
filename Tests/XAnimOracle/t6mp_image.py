"""Isolated-function harness over the retail client image (t6mp.exe, the unwrapped client).

Only single routines of the first-person view are emulated (unicorn), never the game: the image is mapped, a caller
builds the arguments / globals the routine reads in scratch memory and calls it to its return. The x87 control
word is the CRT's _PC_53 default and MXCSR the Windows default, as t6mp runs them.
"""
import os
import struct

import pefile
from unicorn import Uc, UC_ARCH_X86, UC_MODE_32
from unicorn.x86_const import *

T6MP = os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe')
BASE = 0x400000
HEAP = 0x40000000
HEAP_SIZE = 0x02000000
STACK = 0x20000000
STACK_SIZE = 0x00100000
SENTINEL = 0x7ff0f000
TEB = 0x7ff00000


class T6mpImage:
    def __init__(self):
        pe = pefile.PE(T6MP, fast_load=True)
        img = bytearray(pe.get_memory_mapped_image())
        size = max(s.VirtualAddress + max(s.Misc_VirtualSize, s.SizeOfRawData) for s in pe.sections)
        if len(img) < size:
            img += bytes(size - len(img))
        self.img = bytes(img)
        self.uc = Uc(UC_ARCH_X86, UC_MODE_32)
        self.uc.mem_map(BASE, (len(self.img) + 0xfff) & ~0xfff)
        self.uc.mem_write(BASE, self.img)
        self.uc.mem_map(HEAP, HEAP_SIZE)
        self.uc.mem_map(STACK - STACK_SIZE, STACK_SIZE * 2)
        self.uc.mem_map(TEB, 0x10000)
        self.uc.mem_write(TEB + 0x18, struct.pack('<I', TEB))
        self.uc.mem_write(SENTINEL, b'\xf4')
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

    def alloc(self, size, align=16):
        self.heap = (self.heap + align - 1) & ~(align - 1)
        a = self.heap
        self.heap += size
        if self.heap > HEAP + HEAP_SIZE:
            raise MemoryError('heap exhausted')
        self.uc.mem_write(a, b'\0' * size)
        return a

    def reset_heap(self):
        self.heap = HEAP

    def write(self, a, data): self.uc.mem_write(a, bytes(data))
    def read(self, a, n): return bytes(self.uc.mem_read(a, n))
    def w32(self, a, v): self.write(a, struct.pack('<I', v & 0xffffffff))
    def r32(self, a): return struct.unpack('<I', self.read(a, 4))[0]
    def wf(self, a, *values): self.write(a, struct.pack('<%df' % len(values), *values))
    def rf(self, a, n=1): return list(struct.unpack('<%df' % n, self.read(a, 4 * n)))
    def rbits(self, a, n=1): return list(struct.unpack('<%dI' % n, self.read(a, 4 * n)))

    def fake_dvar(self, kind, *values):
        """A dvar_t: type +0x10 (2 float, 6 int, 5 vec2 here only read as raw floats), current +0x18."""
        d = self.alloc(0x60)
        self.w32(d + 0x10, kind)
        self.wf(d + 0x18, *values)
        return d

    def call(self, function, args=(), regs=None, limit=5_000_000):
        uc = self.uc
        sp = STACK - 0x100
        for value in reversed(list(args)):
            sp -= 4
            uc.mem_write(sp, struct.pack('<I', value & 0xffffffff))
        sp -= 4
        uc.mem_write(sp, struct.pack('<I', SENTINEL))
        uc.reg_write(UC_X86_REG_ESP, sp)
        uc.reg_write(UC_X86_REG_EBP, STACK)
        named = {'eax': UC_X86_REG_EAX, 'ecx': UC_X86_REG_ECX, 'edx': UC_X86_REG_EDX, 'esi': UC_X86_REG_ESI,
                 'edi': UC_X86_REG_EDI, 'ebx': UC_X86_REG_EBX}
        for name, value in (regs or {}).items():
            uc.reg_write(named[name], value & 0xffffffff)
        uc.reg_write(UC_X86_REG_FPCW, 0x27f)
        uc.reg_write(UC_X86_REG_FPSW, 0)
        uc.reg_write(UC_X86_REG_FPTAG, 0xffff)
        uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)
        uc.emu_start(function, SENTINEL, count=limit)
        if uc.reg_read(UC_X86_REG_EIP) != SENTINEL:
            raise RuntimeError('t6mp call %#x did not return' % function)
        return uc.reg_read(UC_X86_REG_EAX)

    def st0(self):
        """ST0 after a call returning on the x87 stack (physical register TOP from the status word), as a Python float
        (the 80-bit value; exact for the 53-bit precision-controlled results t6mp produces)."""
        top = (self.uc.reg_read(UC_X86_REG_FPSW) >> 11) & 7
        mantissa, exponent = self.uc.reg_read(UC_X86_REG_FP0 + top)
        sign = -1.0 if exponent & 0x8000 else 1.0
        e = exponent & 0x7fff
        if e == 0 and mantissa == 0:
            return sign * 0.0
        return sign * mantissa * 2.0 ** (e - 16383 - 63)
