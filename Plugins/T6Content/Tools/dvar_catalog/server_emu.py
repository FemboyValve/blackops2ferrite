# The dedicated server image (CoDMPServer_s_PC.exe + its linker map) as evidence for the two boot functions whose t6mp
# bodies are encrypted in the client image (Steam CEG: t6mp reaches them through the protected-call thunks 00518c70 /
# 00607d40, and the dvar names they register have no plain reference in t6mp): BG_RegisterDvars and LiveStats_Init.
# The server compile of the same functions is emulated: registrations (REG) with their exact value / domain words and
# the named callees in order (EXT).
import re
import struct

import capstone
import pefile
from unicorn import *
from unicorn.x86_const import *

BASE = 0x400000
IMPBASE = 0x7fe00000
STACK = 0x20000000
RET = 0x7ff0f000
FAKE = 0x30000000


class ServerImage:
    def __init__(self, exe_path, map_path):
        pe = pefile.PE(exe_path, fast_load=True)
        pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY['IMAGE_DIRECTORY_ENTRY_IMPORT']])
        img = bytearray(pe.get_memory_mapped_image())
        self.imports = {}
        k = 0
        for entry in pe.DIRECTORY_ENTRY_IMPORT:
            for imp in entry.imports:
                fake = IMPBASE + k * 16
                k += 1
                self.imports[fake] = (imp.name or b'ord%d' % imp.ordinal).decode()
                struct.pack_into('<I', img, imp.address - BASE, fake)
        self.img = bytes(img)
        self.addr2sym = {}
        for line in open(map_path, encoding='latin1'):
            m = re.match(r'\s*[0-9a-f]{4}:[0-9a-f]{8}\s+(\S+)\s+([0-9a-f]{8})\s+(f\s+)?', line)
            if m and m.group(3):
                a = int(m.group(2), 16)
                if a >= BASE:
                    self.addr2sym.setdefault(a, m.group(1))
        self.fn = {}
        for a, n in self.addr2sym.items():
            mm = re.match(r'\?([^@]+)@', n)
            self.fn.setdefault(mm.group(1) if mm else n.lstrip('_'), a)
        self.names = {a: (re.match(r'\?([^@]+)@', n).group(1) if n.startswith('?') else n.lstrip('_'))
                      for a, n in self.addr2sym.items()}
        self.md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
        self.rv = self.fn['Dvar_RegisterVariant']
        self.wrappers = {self.fn[n] for n in ['_Dvar_RegisterBool', '_Dvar_RegisterInt', '_Dvar_RegisterInt64',
                                              '_Dvar_RegisterVec3', '_Dvar_RegisterString', '_Dvar_RegisterEnum',
                                              '_Dvar_RegisterColor', '_Dvar_RegisterLinearRGB',
                                              '_Dvar_RegisterColorXYZ'] if n in self.fn}
        self._retn = {}

    def ret_imm(self, a):
        if a in self._retn:
            return self._retn[a]
        n = 0
        for ins in self.md.disasm(self.img[a - BASE:a - BASE + 0x4000], a):
            if ins.mnemonic == 'ret':
                n = int(ins.op_str, 0) if ins.op_str else 0
                break
        self._retn[a] = n
        return n

    def emulate(self, name):
        """The registrations and named callees of the server function name, every callee but the registration
        wrappers stubbed."""
        img = self.img
        mu = Uc(UC_ARCH_X86, UC_MODE_32)
        mu.mem_map(BASE, (len(img) + 0xfff) & ~0xfff)
        mu.mem_write(BASE, img)
        mu.mem_map(STACK - 0x100000, 0x200000)
        mu.mem_map(FAKE, 0x1000000)
        mu.mem_map(0, 0x1000)
        mu.mem_map(0x7ff00000, 0x10000)
        mu.mem_map(IMPBASE, 0x10000)
        teb = 0x7ff00000
        mu.mem_write(teb + 0x18, struct.pack('<I', teb))
        mu.mem_write(teb + 0x2c, struct.pack('<I', 0x7ff01000))
        for i in range(16):
            mu.mem_write(0x7ff01000 + 4 * i, struct.pack('<I', 0x7ff02000 + 0x400 * i))
        gdt = 0x7ff08000

        def ge(base, limit, access, flags):
            return struct.pack('<Q', (limit & 0xffff) | ((base & 0xffffff) << 16) | (access << 40) |
                               (((limit >> 16) & 0xf) << 48) | (flags << 52) | (((base >> 24) & 0xff) << 56))
        mu.mem_write(gdt + 24, ge(0, 0xfffff, 0x93, 0xc))
        mu.mem_write(gdt + 32, ge(teb, 0xfff, 0x93, 0x4))
        mu.reg_write(UC_X86_REG_GDTR, (0, gdt, 127, 0))
        for r in (UC_X86_REG_SS, UC_X86_REG_DS, UC_X86_REG_ES):
            mu.reg_write(r, 24)
        mu.reg_write(UC_X86_REG_FS, 32)
        start = self.fn[name]
        events = []
        st = {'fake': FAKE, 'inw': None}
        starts = sorted(self.addr2sym)

        def rd(p, n):
            return bytes(mu.mem_read(p, n))

        def cstr(a):
            if a == 0:
                return None
            out = b''
            while True:
                c = rd(a, 1)
                if c == b'\0':
                    return out
                out += c
                a += 1

        def ret_now(uc, eax, callee):
            esp = uc.reg_read(UC_X86_REG_ESP)
            ra = struct.unpack('<I', uc.mem_read(esp, 4))[0]
            uc.reg_write(UC_X86_REG_ESP, esp + 4 + (self.ret_imm(callee) if callee else 0))
            uc.reg_write(UC_X86_REG_EIP, ra)
            uc.reg_write(UC_X86_REG_EAX, eax)

        import bisect

        def frange(a):
            i = bisect.bisect_right(starts, a) - 1
            return starts[i], starts[i + 1]
        lo, hi = frange(start)

        def hook(uc, address, size, ud):
            if address == RET:
                uc.emu_stop()
                return
            if address in self.imports:
                esp = uc.reg_read(UC_X86_REG_ESP)
                ra = struct.unpack('<I', uc.mem_read(esp, 4))[0]
                uc.reg_write(UC_X86_REG_ESP, esp + 4)
                uc.reg_write(UC_X86_REG_EIP, ra)
                uc.reg_write(UC_X86_REG_EAX, 0)
                return
            if lo <= address < hi:
                return
            if st['inw'] and st['inw'][0] <= address < st['inw'][1]:
                return
            if address == self.rv:
                esp = uc.reg_read(UC_X86_REG_ESP)
                a = rd(esp + 4, 0x30)
                nm, typ, flags, desc = struct.unpack_from('<IiII', a, 0)
                b1, b2 = a[0x10:0x20], rd(esp + 0x24, 16)
                strings = None
                if typ == 7:
                    cnt, ptr = struct.unpack_from('<iI', b2, 0)
                    strings = [cstr(struct.unpack('<I', rd(ptr + 4 * i, 4))[0]) for i in range(cnt)]
                sval = cstr(struct.unpack_from('<I', b1, 0)[0]) if typ == 8 else None
                fake = st['fake']
                st['fake'] += 0x60
                uc.mem_write(fake, struct.pack('<IIIIi', nm, desc, 0, flags, typ))
                uc.mem_write(fake + 0x18, b1)
                events.append(('REG', cstr(nm), typ, flags, cstr(desc), b1, b2, strings, sval))
                ret_now(uc, fake, None)
                return
            if address in self.wrappers:
                st['inw'] = frange(address)
                return
            if address in self.addr2sym:
                events.append(('EXT', self.names[address], address))
                ret_now(uc, 0, address)
                return
        mu.hook_add(UC_HOOK_CODE, hook)
        mu.mem_write(STACK, struct.pack('<I', RET))
        mu.reg_write(UC_X86_REG_ESP, STACK)
        try:
            mu.emu_start(start, RET, count=5000000)
        except UcError as e:
            events.append(('FAULT', str(e), mu.reg_read(UC_X86_REG_EIP)))
        return events
