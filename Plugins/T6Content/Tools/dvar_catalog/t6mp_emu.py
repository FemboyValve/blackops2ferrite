# Emulation of the retail client's boot-time dvar registrations (t6mp.exe, unicorn, block hooks).
#
# One "frame" is a function the boot enters: its own code runs; of its callees
#   * Dvar_RegisterVariant (008c9660) is observed: the arguments are recorded (REG) and the call answers a dvar
#     record the emulation keeps (fake dvar_t at FAKE.., same layout as dvar_t: flags +0xc, type +0x10, current +0x18,
#     latched +0x28, reset +0x38, domain +0x48), so later Dvar_Get* / Dvar_FindVar see the registration;
#   * the registrations the compiler inlined (Dvar_Init writes s_dvarPool itself) are read from the new pool slot
#     (INLINEREG, in the order g_dvarCount was stored);
#   * registration wrappers, the dvar getters and small leaf functions run for real;
#   * Dvar_FindVar / Dvar_FindMalleableVar, the dvar setters, the string formatters and CopyString run in Python;
#   * HAND callees (hardware-dependent registrations transcribed by hand in C#) are recorded and skipped;
#   * a callee for which enter(address) is true becomes a nested frame (ENTER / LEAVE);
#   * every other callee is stubbed (EXT): it returns 0 (or stub_ret[address]) and pops its stdcall arguments.
# A frame that faults or runs away is abandoned (LEAVE 'crashed'); its caller continues as if it had returned 0.
import re
import struct

import capstone
from unicorn import *
from unicorn.x86_const import *

from . import t6mp_image as T

RV = 0x8c9660
FAKE = 0x30000000
STACK = 0x20000000
RET = 0x7ff0f000
G_DVAR_COUNT = 0x2a7fc4c                                          # g_dvarCount
POOL_BEGIN, POOL_END = 0x2a1fc48, 0x2a1fc48 + 0x1000 * 0x60      # s_dvarPool
FIND_VAR = {0x42d410, 0x8c87f0}           # Dvar_FindVar (name at [esp+4]), Dvar_FindMalleableVar (name in eax)
COPY_STRING = {0x5f02d0}                  # CopyString
FORMATTERS = {0xa73d89: 'sprintf', 0x539660: 'va', 0xa751ce: '_snprintf', 0x41aa60: '_snprintf'}   # 0041aa60 Com_sprintf
DVAR_GETTERS = {0x478710, 0x441060, 0x6f53a0, 0x5be6f0}   # Dvar_GetBool / GetInt / GetString / GetFloat: run for real
# Pure helpers that run for real: 0046e3f0 formats the build string into a global (the version dvar's text).
RUN_INLINE = {0x46e3f0}
SETTERS = {0x59d510: 'Dvar_SetBool', 0x4100c0: 'Dvar_SetInt', 0x413900: 'Dvar_SetIntFromSource',
           0x508300: 'Dvar_SetFloat', 0x6bedc0: 'Dvar_SetFloatFromSource', 0x47f0a0: 'Dvar_SetStringFromSource'}
NOT_WRAPPERS = {0x546a10}                 # Dvar_SetFromStringByNameFromSource (registers "External Dvar"s)
CALLEE_SAVED = (UC_X86_REG_EBX, UC_X86_REG_ESI, UC_X86_REG_EDI, UC_X86_REG_EBP)
FRAME_BUDGET = 300000                     # blocks a frame may run on its own before it counts as stuck
IMPORT_ARGS = {'VirtualAlloc': 4, 'VirtualFree': 3, 'HeapAlloc': 3, 'GetProcessHeap': 0, 'timeGetTime': 0,
               'QueryPerformanceCounter': 1, 'QueryPerformanceFrequency': 1, 'GetTickCount': 0, 'Sleep': 1,
               'InitializeCriticalSection': 1, 'EnterCriticalSection': 1, 'LeaveCriticalSection': 1, 'CreateEventA': 4,
               'SetEvent': 1, 'ResetEvent': 1, 'WaitForSingleObject': 2, 'GetCurrentThreadId': 0, 'CreateThread': 6,
               'GetSystemInfo': 1, 'GlobalMemoryStatus': 1, 'GlobalMemoryStatusEx': 1, 'InterlockedIncrement': 1,
               'InterlockedDecrement': 1, 'InterlockedExchange': 2, 'InterlockedCompareExchange': 3,
               'GetModuleHandleA': 1, 'GetProcAddress': 2, 'LoadLibraryA': 1, 'TlsGetValue': 1, 'TlsSetValue': 2,
               'OutputDebugStringA': 1, 'GetLastError': 0, 'SetLastError': 1, 'CloseHandle': 1}

_md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
_wcache = {}
_lastins = {}
_retn = {}


def linear(a, limit=0x400):
    out = []
    for ins in _md.disasm(T.IMG[a - T.BASE:a - T.BASE + limit], a):
        out.append(ins)
        if ins.mnemonic in ('ret', 'int3'):
            break
    return out


def _is_ident_string(a):
    if not (0x770000 <= a - T.BASE < len(T.IMG)):     # .rdata and after
        return False
    s = T.image_cstr(a, 96)
    return bool(s) and re.fullmatch(rb'[A-Za-z_][A-Za-z0-9_]*', s) is not None


def is_wrapper(a, depth=0):
    """A registration wrapper: small, names no dvar itself, reaches Dvar_RegisterVariant within two call levels."""
    if a == RV:
        return True
    if a in NOT_WRAPPERS:
        return False
    if a in _wcache:
        return _wcache[a]
    _wcache[a] = False
    ins = linear(a)
    if sum(i.size for i in ins) > 0x200:
        return False
    if any(_is_ident_string(int(x, 16)) for i in ins for x in re.findall(r'0x[0-9a-f]{6,8}', i.op_str)):
        return False
    tg = [int(i.op_str, 16) for i in ins if i.mnemonic in ('call', 'jmp') and i.op_str.startswith('0x')]
    r = any(t == RV or (depth < 2 and not (a <= t < a + 0x200) and is_wrapper(t, depth + 1)) for t in tg)
    _wcache[a] = r
    return r


def is_leaf(a):
    ins = linear(a, 0x80)
    return bool(ins) and ins[-1].mnemonic == 'ret' and \
        not any(i.mnemonic in ('call', 'jmp') or i.mnemonic.startswith('j') for i in ins)


def ret_imm(a):
    if a in _retn:
        return _retn[a]
    n = 0
    for ins in linear(a, 0x4000):
        if ins.mnemonic == 'ret':
            n = int(ins.op_str, 0) if ins.op_str else 0
            break
    _retn[a] = n
    return n


def cformat(fmt, argp, u32, rd):
    out = b''
    i = 0
    while i < len(fmt):
        c = fmt[i:i + 1]
        if c != b'%':
            out += c
            i += 1
            continue
        j = i + 1
        while fmt[j:j + 1] and fmt[j:j + 1] in b'-+ #0123456789.':
            j += 1
        flags_width = fmt[i:j].decode()
        wide = False
        while fmt[j:j + 1] in (b'l', b'h') or fmt[j:j + 3] == b'I64':
            if fmt[j:j + 3] == b'I64' or fmt[j:j + 2] == b'll':
                wide = True
                j += 3 if fmt[j:j + 3] == b'I64' else 2
            else:
                j += 1
        conv = fmt[j:j + 1]
        spec = flags_width + conv.decode('latin1')
        if conv == b'%':
            out += b'%'
        elif conv in b'dixXuc':
            if wide:
                v = struct.unpack('<Q', rd(argp, 8))[0]
                argp += 8
                if conv in b'di':
                    v = v - (1 << 64) if v & (1 << 63) else v
            else:
                v = u32(argp)
                argp += 4
                if conv in b'di':
                    v = v - (1 << 32) if v & 0x80000000 else v
            out += (spec % v).encode() if conv != b'c' else bytes([v & 0xff])
        elif conv == b's':
            p = u32(argp)
            argp += 4
            out += (T.cstr(rd, p) if p else b'(null)') or b''
        elif conv in b'fg':
            v = struct.unpack('<d', rd(argp, 8))[0]
            argp += 8
            out += (spec % v).encode()
        else:
            raise ValueError('format %r' % spec)
        i = j + 1
    return out


def make_machine():
    mu = Uc(UC_ARCH_X86, UC_MODE_32)
    mu.mem_map(T.BASE, (len(T.IMG) + 0xfff) & ~0xfff)
    mu.mem_write(T.BASE, T.IMG)
    mu.mem_map(STACK - 0x100000, 0x200000)
    mu.mem_map(FAKE, 0x1000000)
    mu.mem_map(0, 0x1000)
    mu.mem_map(0x7ff00000, 0x10000)
    mu.mem_map(T.IMPBASE, 0x10000)
    mu.mem_map(0x40000000, 0x4000000)
    teb, tlsarr, tlsblk = 0x7ff00000, 0x7ff01000, 0x7ff02000
    mu.mem_write(teb + 0x18, struct.pack('<I', teb))
    mu.mem_write(teb + 0x2c, struct.pack('<I', tlsarr))
    for i in range(16):
        mu.mem_write(tlsarr + 4 * i, struct.pack('<I', tlsblk + 0x400 * i))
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
    return mu


class Machine:
    """One emulated process: the machine and the dvars registered so far (by lowercase name)."""

    def __init__(self):
        self.mu = make_machine()
        self.fake = FAKE
        self.arena = 0x40000000
        self.byname = {}
        self.vabuf = 0x7ff0a000


def emulate(start, machine=None, max_blocks=400000, enter=None, stub_ret=None, hand=None, redirect=None, args=()):
    """Runs the t6mp function at start as a frame; returns the event list (see the file header)."""
    m = machine or Machine()
    mu = m.mu
    stub_ret = stub_ret or {}
    hand = hand or {}
    redirect = redirect or {}
    events = []
    frames = [[RET, start, [], STACK, 0]]   # return address, function, run-inline return stack, esp at entry, blocks
    st = {'prev': None, 'n': 0, 'pending': []}

    def ret_now(uc, eax, pop=0):
        st['prev'] = None
        esp = uc.reg_read(UC_X86_REG_ESP)
        ra = struct.unpack('<I', uc.mem_read(esp, 4))[0]
        uc.reg_write(UC_X86_REG_ESP, esp + 4 + pop)
        uc.reg_write(UC_X86_REG_EIP, ra)
        uc.reg_write(UC_X86_REG_EAX, eax)

    def rd(p, n):
        return bytes(mu.mem_read(p, n))

    def u32(p):
        return struct.unpack('<I', mu.mem_read(p, 4))[0]

    def stack():
        return tuple(f[1] for f in frames)

    def saved_regs(uc):
        return [uc.reg_read(r) for r in CALLEE_SAVED]

    def flush_new_dvars():
        for idx, pos, fr in st['pending']:
            slot = POOL_BEGIN + idx * 0x60
            d = rd(slot, 0x60)
            nm = T.cstr(rd, struct.unpack_from('<I', d, 0)[0])
            flags, typ = struct.unpack_from('<Ii', d, 0xc)
            sval = T.cstr(rd, struct.unpack_from('<I', d, 0x38)[0]) if typ == 8 else None
            events[pos] = ('INLINEREG', nm, typ, flags, T.cstr(rd, struct.unpack_from('<I', d, 4)[0]), d[0x38:0x48],
                           d[0x48:0x58], None, sval, fr)
            m.byname[(nm or b'').lower()] = slot
        st['pending'] = []

    def hook(uc, address, size, ud):
        st['n'] += 1
        if st['n'] > max_blocks:
            events.append(('FAULT', 'block budget', address, stack()))
            uc.emu_stop()
            return
        if len(frames) > 1:
            frames[-1][4] += 1
            if frames[-1][4] > FRAME_BUDGET:
                events.append(('FAULT', 'frame budget', address, stack()))
                uc.emu_stop()
                return
        prev = st['prev']
        st['prev'] = (address, size)
        if prev is not None:
            lb = _lastins.get(prev)
            if lb is None:
                pa0, ps0 = prev
                ins = list(_md.disasm(T.IMG[pa0 - T.BASE:pa0 - T.BASE + ps0], pa0)) \
                    if T.BASE <= pa0 < T.BASE + len(T.IMG) else []
                lb = _lastins[prev] = (ins[-1].address, ins[-1].size, ins[-1].mnemonic) if ins else (0, 0, '')
            prev = lb
        if address == RET:
            uc.emu_stop()
            return
        if address < 0x1000 or (not (T.CODE_BEGIN <= address < T.CODE_END) and address not in T.IMPORTS):
            events.append(('EXT', address, (), ()))   # a call through a NULL / non-code function pointer
            ret_now(uc, 0)
            return
        if address == RV:
            esp = uc.reg_read(UC_X86_REG_ESP)
            a = rd(esp + 4, 0x2c)
            typ, flags = struct.unpack_from('<iI', a, 0)
            b1, b2 = a[8:0x18], a[0x18:0x28]
            desc = struct.unpack_from('<I', a, 0x28)[0]
            nm = T.cstr(rd, uc.reg_read(UC_X86_REG_EDI))
            strings = None
            if typ == 7:
                cnt, ptr = struct.unpack_from('<iI', b2, 0)
                strings = [T.cstr(rd, u32(ptr + 4 * i)) for i in range(cnt)]
            sval = T.cstr(rd, struct.unpack_from('<I', b1, 0)[0]) if typ == 8 else None
            key = (nm or b'').lower()
            if key in m.byname:
                fake = m.byname[key]
                mu.mem_write(fake + 0xc, struct.pack('<I', u32(fake + 0xc) | flags))
            else:
                fake = m.fake
                m.fake += 0x60
                mu.mem_write(fake, struct.pack('<IIIIi', uc.reg_read(UC_X86_REG_EDI), desc, 0, flags, typ) +
                             bytes(4) + b1 + b1 + b1 + b2)
                m.byname[key] = fake
            events.append(('REG', nm, typ, flags, T.cstr(rd, desc), b1, b2, strings, sval, stack()))
            ret_now(uc, fake)
            return
        if address in FORMATTERS:
            esp = uc.reg_read(UC_X86_REG_ESP)
            kind = FORMATTERS[address]
            if kind == 'va':
                fmt, argp = u32(esp + 4), esp + 8
                dest = m.vabuf
                m.vabuf = 0x7ff0a000 + ((m.vabuf - 0x7ff0a000 + 0x400) % 0x4000)
            elif kind == 'sprintf':
                dest, fmt, argp = u32(esp + 4), u32(esp + 8), esp + 12
            else:
                dest, fmt, argp = u32(esp + 4), u32(esp + 12), esp + 16
            text = cformat(T.cstr(rd, fmt) or b'', argp, u32, rd)
            mu.mem_write(dest, text + bytes(1))
            ret_now(uc, dest if kind == 'va' else len(text))
            return
        if address in COPY_STRING:
            ret_now(uc, u32(uc.reg_read(UC_X86_REG_ESP) + 4))
            return
        if address in FIND_VAR:
            if st['pending']:
                flush_new_dvars()
            p = u32(uc.reg_read(UC_X86_REG_ESP) + 4) if address == 0x42d410 else uc.reg_read(UC_X86_REG_EAX)
            nm = T.cstr(rd, p) if p else None
            ret_now(uc, m.byname.get((nm or b'').lower(), 0))
            return
        if address in SETTERS:
            args = struct.unpack('<3I', rd(uc.reg_read(UC_X86_REG_ESP) + 4, 12))
            kind = SETTERS[address]
            dv = args[0]
            name = T.cstr(rd, u32(dv)) if dv else None
            sval = T.cstr(rd, args[1]) if kind == 'Dvar_SetStringFromSource' and args[1] else None
            events.append(('DVAROP', kind, name, args, sval, stack()))
            if dv:
                if kind == 'Dvar_SetBool':
                    mu.mem_write(dv + 0x18, bytes([args[1] & 0xff]))
                else:
                    mu.mem_write(dv + 0x18, struct.pack('<I', args[1]))
            ret_now(uc, 0)
            return
        if address in T.IMPORTS:
            nm = T.IMPORTS[address]
            args = struct.unpack('<4I', rd(uc.reg_read(UC_X86_REG_ESP) + 4, 16))
            rv = 0
            if nm in ('VirtualAlloc', 'HeapAlloc'):
                size_ = args[1] if nm == 'VirtualAlloc' else args[2]
                if nm == 'VirtualAlloc' and args[0]:
                    rv = args[0]
                else:
                    rv = m.arena
                    m.arena += (size_ + 0xfff) & ~0xfff
            elif nm == 'GetCurrentThreadId':
                rv = 1
            ret_now(uc, rv, 4 * IMPORT_ARGS.get(nm, 0))
            return
        top = frames[-1]
        if top[2] and address == top[2][-1]:
            top[2].pop()
            return
        if address == top[0] and len(frames) > 1:
            if st['pending']:
                flush_new_dvars()
            frames.pop()
            events.append(('LEAVE', top[1]))
            return
        if prev is None or top[2]:
            return
        pa, ps, mn = prev
        if address == pa + ps or mn not in ('call', 'jmp') or (mn == 'jmp' and address not in hand and
                                                               address not in RUN_INLINE):
            return
        # a callee of the frame being run (or a tail jump to a recorded / inline-run function)
        if address in RUN_INLINE and mn == 'call':
            top[2].append(pa + ps)
            return
        if address in hand:
            args = struct.unpack('<4I', rd(uc.reg_read(UC_X86_REG_ESP) + 4, 16))
            events.append(('HAND', hand[address], address, args, [T.image_cstr(x) if T.CODE_END <= x < T.BASE + len(T.IMG)
                                                                   else None for x in args], stack()))
            ret_now(uc, 0, ret_imm(address))
            return
        if address in DVAR_GETTERS or is_wrapper(address) or is_leaf(address):
            top[2].append(pa + ps)
            return
        esp = uc.reg_read(UC_X86_REG_ESP)
        if address in redirect:
            target = redirect.pop(address)   # once: the call that starts the thread; later calls find it started
            frames.append([pa + ps, target, [], esp, 0, saved_regs(uc)])
            events.append(('ENTER', target, address))
            uc.reg_write(UC_X86_REG_EIP, target)
            st['prev'] = None
            return
        if enter is not None and all(f[1] != address for f in frames) and enter(address):
            frames.append([pa + ps, address, [], esp, 0, saved_regs(uc)])
            events.append(('ENTER', address, None))
            return
        args = struct.unpack('<4I', rd(esp + 4, 16))
        events.append(('EXT', address, args, stack()))
        rv = stub_ret[address] if address in stub_ret else 0
        ret_now(uc, rv, ret_imm(address))

    def count_write(uc, access, address, size, value, ud):
        st['pending'].append((value - 1, len(events), stack()))
        events.append(('INLINEREG_PENDING', value - 1))

    def bad(uc, access, address, size, value, ud):
        events.append(('FAULT', 'unmapped %#x' % address, uc.reg_read(UC_X86_REG_EIP), stack()))
        return False

    h1 = mu.hook_add(UC_HOOK_BLOCK, hook)
    h2 = mu.hook_add(UC_HOOK_MEM_UNMAPPED, bad)
    h3 = mu.hook_add(UC_HOOK_MEM_WRITE, count_write, begin=G_DVAR_COUNT, end=G_DVAR_COUNT + 3)
    mu.mem_write(STACK, struct.pack('<I', RET) + b''.join(struct.pack('<I', x) for x in args))
    mu.reg_write(UC_X86_REG_ESP, STACK)
    pc = start
    while True:
        try:
            mu.emu_start(pc, RET, count=0)
        except UcError as e:
            events.append(('FAULT', str(e), mu.reg_read(UC_X86_REG_EIP), stack()))
        last = events[-1] if events else None
        if last is not None and last[0] == 'FAULT' and len(frames) > 1:
            fr = frames.pop()
            events.append(('LEAVE', fr[1], 'crashed'))
            mu.reg_write(UC_X86_REG_ESP, fr[3] + 4 + ret_imm(fr[1]))
            mu.reg_write(UC_X86_REG_EAX, 0)
            for reg, v in zip(CALLEE_SAVED, fr[5]):   # the abandoned function's callee-saved registers, as a return
                mu.reg_write(reg, v)
            st['prev'] = None
            pc = fr[0]
            continue
        break
    if st['pending']:
        flush_new_dvars()
    mu.hook_del(h1)
    mu.hook_del(h2)
    mu.hook_del(h3)
    return events
