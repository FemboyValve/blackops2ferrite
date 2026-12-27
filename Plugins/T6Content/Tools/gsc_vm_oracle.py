#!/usr/bin/env python3
"""
Oracle for the GSC VM lane D (Docs/T6GscVmContract.md): runs a scenario in t6mp's own interpreter (VM_Execute 008f55b0
and the cscr_vm entry points) under unicorn and compares its opcode transcript with the one `T6ContentTests gsc-vm run`
wrote for the port, line by line.

Input: the folder `T6ContentTests gsc-vm dump <install> <dir> [map]` writes (every script object by asset name and
objects.txt: name, the zone address the port loads it at, length), a scenario (GscVmOracle/scenarios/*.txt) and the
port's transcript of it. The objects are mapped at the port's zone address + 0x40000000 (gsc_link_oracle.LinkMachine),
so a code position translates back by that delta; the memory tree's node array (t6mp 02c22f80) maps to the port's
MT window 0x00100000, g_EndPos (02e28078) to the port's 0xf0f00000, gEmptyObj / the stub functions (02da2f80,
00d6fc44 / 00d6fc58) to the linker's static region 0xf0000000. Object ids, string ids and every other value compare as
they are: the port's pools are t6mp's.

The session is the port's: SL_Init, GScr_LoadConsts, Scr_InitVariables of both instances, Scr_VM_Init (008f3db0,
edi = 0) and Scr_InitSystem (0051a710), then the scenario (load: Scr_BeginLoadScripts(0, 1) 00630440, Scr_LoadScript
0043b2c0, Scr_EndLoadScripts 00586220; exec: Scr_GetFunctionHandle 00617550, Scr_AddInt 00523b50 / Scr_AddFloat
006025a0 / Scr_AddString 0048f350 / Scr_AddObject 00477f50 (o:level) / Scr_AddVector 0052c450, Scr_ExecThread 004a55a0, Scr_FreeThread 005dd4c0; notify: Scr_NotifyLevel 00508660;
frame: the clock and level.time (02367318) + 50, Scr_IncTime 00417c90). Answered in Python besides LinkMachine's
stand-ins: timeGetTime 00536be0 and Sys_Milliseconds 005bd480 (the scenario clock), Scr_VM_Init's two anti-tamper
code checksums 0041af30 / 007090c0 (pass), its Dvar_RegisterBool("sv_clientside") 005cadf0 (a dummy dvar) and
Cmd_AddCommand("deadcode") 006b4b20. The transcript hook is VM_Execute's dispatch (008f5668: ebx the position, esi the
top, edi the instance).

Usage: python Tools/gsc_vm_oracle.py <dump dir> <scenario> <port transcript> [--out <t6mp transcript>] [--t6mp PATH]
"""
import argparse
import os
import struct
import sys

from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EBX, UC_X86_REG_ESI, UC_X86_REG_EDI

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_strings_oracle as so  # noqa: E402
import gsc_link_oracle as lo  # noqa: E402

SL_INIT, LOAD_CONSTS, INIT_VARIABLES = 0x61a670, 0x565f30, 0x515480
SCR_VM_INIT, SCR_INIT_SYSTEM = 0x8f3db0, 0x51a710
BEGIN_LOAD, LOAD_SCRIPT, END_LOAD = 0x630440, 0x43b2c0, 0x586220
GET_FUNCTION_HANDLE = 0x617550
ADD_INT, ADD_FLOAT, ADD_STRING, ADD_OBJECT, ADD_VECTOR = 0x523b50, 0x6025a0, 0x48f350, 0x477f50, 0x52c450
EXEC_THREAD, FREE_THREAD = 0x4a55a0, 0x5dd4c0
NOTIFY_LEVEL = 0x508660
INC_TIME = 0x417c90
TIME_GET_TIME, SYS_MILLISECONDS = 0x536be0, 0x5bd480
CHECKSUMS = (0x41af30, 0x7090c0)
DVAR_REGISTER_BOOL, CMD_ADD_COMMAND = 0x5cadf0, 0x6b4b20
LEVEL_TIME = 0x2367318
LOOP = 0x8f5668
# GSCVM_TRACE_STRING=<hex string value>: after every opcode, that script string's RefString word (refcount, user,
# length byte), as T6ContentTests gsc-vm run writes it with the same variable (reference-count bugs).
TRACE_STRING = int(os.environ['GSCVM_TRACE_STRING'], 16) if os.environ.get('GSCVM_TRACE_STRING') else None
OP_BUDGET = 200000     # opcodes per scenario step, as T6ContentTests gsc-vm run (OpBudget)
GSCRVARPUB = 0x2e1a500
STACK0 = 0x2e1a870      # gScrVmPub[0].stack

MT_NODES, MT_SIZE, PORT_MT = 0x2c22f80, 0x180000, 0x00100000
MT_HEAD = 0x2c22a80        # gScrMemTreeGlob.head[17]
G_ENDPOS, PORT_ENDPOS = 0x2e28078, 0xf0f00000
EMPTY_OBJ, STUBS, PORT_STATIC = 0x2da2f80, 0xd6fc44, 0xf0000000
# Types whose u is an address: vector, code position, precodepos, function, stack, developer code position.
# Undefined's u is whatever the slot held last (a stale code position, float bits, ...): both sides print it as '-'.
ADDRESS_TYPES = (4, 8, 9, 10, 11, 13)


def to_port(v):
    if MT_NODES <= v < MT_NODES + MT_SIZE:
        return v - MT_NODES + PORT_MT
    if v == G_ENDPOS:
        return PORT_ENDPOS
    if EMPTY_OBJ <= v < EMPTY_OBJ + 0x40:
        return v - EMPTY_OBJ + PORT_STATIC
    if STUBS <= v < STUBS + 0x28:
        return v - STUBS + PORT_STATIC + 0x40
    return lo.to_port(v)


def words(line):
    out, cur, quoted = [], '', False
    for c in line:
        if c == '"':
            quoted = not quoted
        elif c == ' ' and not quoted:
            if cur:
                out.append(cur)
            cur = ''
        else:
            cur += c
    if cur:
        out.append(cur)
    return out


class OpBudget(Exception):
    pass


class VmMachine(lo.LinkMachine):
    def __init__(self, objects, pristine):
        super().__init__(objects, pristine)
        uc = self.uc
        self.events = []
        self.ms = 0
        self.level_time = 0
        self.step_ops = 0
        self.mt_digest = False
        self.null_reported = False
        for address, fn in ((TIME_GET_TIME, self._clock), (SYS_MILLISECONDS, self._clock),
                            (CHECKSUMS[0], self._pass), (CHECKSUMS[1], self._pass),
                            (DVAR_REGISTER_BOOL, self._dvar), (CMD_ADD_COMMAND, self._nothing),
                            (LOOP, self._opcode)):
            uc.hook_add(UC_HOOK_CODE, fn, begin=address, end=address)
        self.dummy_dvar = self.alloc(0x60)
        uc.mem_write(self.dummy_dvar, bytes(0x60))

    def _clock(self, uc, address, size, user):
        self._ret(self.ms)

    def _pass(self, uc, address, size, user):
        self._ret(1)

    def _dvar(self, uc, address, size, user):
        self._ret(self.dummy_dvar)

    def _nothing(self, uc, address, size, user):
        self._ret(0)

    def _opcode(self, uc, address, size, user):
        pos = uc.reg_read(UC_X86_REG_EBX)
        top = uc.reg_read(UC_X86_REG_ESI)
        inst = uc.reg_read(UC_X86_REG_EDI)
        if inst != 0:
            raise RuntimeError('the client instance ran an opcode')
        op = bytes(uc.mem_read(pos, 1))[0]
        typ, u = struct.unpack('<iI', uc.mem_read(top, 8))
        if typ in ADDRESS_TYPES:
            u = to_port(u)
        self.events.append('op %08x %02x %d %d:%s' % (to_port(pos), op, (top - STACK0) // 8, typ, '-' if typ == 0 else '%08x' % u))
        if TRACE_STRING is not None:
            self.events.append('  ref %x %08x' % (TRACE_STRING, self.u32(MT_NODES + TRACE_STRING * 0x18)))
        if self.mt_digest and not self.null_reported and self.u32(MT_NODES) != 0:
            self.null_reported = True
            self.events.append('null leaf %08x at %08x' % (self.u32(MT_NODES), to_port(pos)))
        self.step_ops += 1
        if self.step_ops > OP_BUDGET:
            self.budget_pos = to_port(pos)
            raise OpBudget()

    def call_edi(self, fn, args, edi):
        self.uc.reg_write(UC_X86_REG_EDI, edi)
        return self.call(fn, args)

    def put(self, text):
        a = self.alloc(len(text) + 1)
        self.uc.mem_write(a, text.encode('latin1') + b'\0')
        return a

    def push_arg(self, arg):
        kind, value = arg[:2], arg[2:]
        if kind == 'i:':
            self.call(ADD_INT, (0, int(value) & 0xffffffff))
        elif kind == 'f:':
            self.call(ADD_FLOAT, (0, struct.unpack('<I', struct.pack('<f', float(value)))[0]))
        elif kind == 's:':
            self.call(ADD_STRING, (0, self.put(value)))
        elif kind == 'v:':
            vec = self.alloc(12)
            self.uc.mem_write(vec, struct.pack('<3f', *[float(c) for c in value.split(',')]))
            self.call(ADD_VECTOR, (0, vec))
        elif arg == 'o:level':
            self.call(ADD_OBJECT, (0, self.u32(GSCRVARPUB + 0x1c)))
        else:
            raise ValueError('argument %r' % arg)


def run(dump, scenario):
    objects = []
    for line in open(os.path.join(dump, 'objects.txt')).read().split('\n'):
        if line:
            name, addr, length = line.split(' ')
            objects.append((name, int(addr, 16), int(length)))
    pristine = {name: open(os.path.join(dump, name.replace('/', os.sep)), 'rb').read() for name, _, _ in objects}
    m = VmMachine(objects, pristine)
    m.call(SL_INIT)
    m.call(LOAD_CONSTS)
    m.call(INIT_VARIABLES, (0,))
    m.call(INIT_VARIABLES, (1,))
    m.call_edi(SCR_VM_INIT, (), 0)
    m.call(SCR_INIT_SYSTEM, (0,))
    ev = m.events
    for raw in open(scenario).read().split('\n'):
        line = raw.strip()
        if not line or line.startswith('#'):
            continue
        ev.append('> ' + line)
        w = words(line)
        m.step_ops = 0
        try:
            if w[0] == 'load':
                m.call(BEGIN_LOAD, (0, 1))
                for script in w[1:]:
                    ev.append('loaded %s %d' % (script, m.call(LOAD_SCRIPT, (0, m.put(script)))))
                m.call(END_LOAD, (0,))
            elif w[0] == 'exec':
                checksum = m.alloc(4)
                handle = m.call(GET_FUNCTION_HANDLE, (0, m.put(w[1]), m.put(w[2]), checksum, 1))
                ev.append('handle %08x' % to_port(handle))
                for arg in reversed(w[3:]):
                    m.push_arg(arg)
                thread = m.call(EXEC_THREAD, (0, handle, len(w) - 3)) & 0xffff
                ev.append('thread %d' % thread)
                m.call(FREE_THREAD, (0, thread))
            elif w[0] == 'notify':
                for arg in reversed(w[2:]):
                    m.push_arg(arg)
                m.call(NOTIFY_LEVEL, (m.put(w[1]),))
            elif w[0] == 'mtdigest':
                m.mt_digest = True
            elif w[0] == 'developer':
                m.uc.mem_write(GSCRVARPUB + 4, bytes([w[1] != '0']))
            elif w[0] == 'frame':
                for _ in range(int(w[1]) if len(w) > 1 else 1):
                    m.ms += 50
                    m.level_time += 50
                    m.uc.mem_write(LEVEL_TIME, struct.pack('<i', m.level_time))
                    m.call(INC_TIME, (0,))
                    ev.append('time %d' % m.u32(GSCRVARPUB + 0x10))
            else:
                raise ValueError('unknown step %r' % w[0])
            if m.mt_digest:
                ev.append('mt ' + ''.join('%04x' % h for h in struct.unpack('<17H', m.uc.mem_read(MT_HEAD, 34))) +
                          ' null %08x' % m.u32(MT_NODES))
        except OpBudget:
            ev.append('budget %08x' % m.budget_pos)
            break
        except lo.ComError as e:
            ev.append('Com_Error %s' % str(e).rstrip('\n'))
            break
    return ev


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('dump')
    ap.add_argument('scenario')
    ap.add_argument('port')
    ap.add_argument('--out')
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    t6mp = run(a.dump, a.scenario)
    if a.out:
        open(a.out, 'w', newline='\n').write('\n'.join(t6mp) + '\n')
    # The port's own lines that t6mp has no counterpart for: its link reports and prints (none are expected here).
    port = [l for l in open(a.port, encoding='latin1').read().split('\n') if l and not l.startswith(('link ', 'print '))]
    ops = sum(1 for l in t6mp if l.startswith('op '))
    for i, (p, t) in enumerate(zip(port, t6mp)):
        if p != t:
            print('first difference at line %d:\n  port %s\n  t6mp %s' % (i + 1, p, t))
            for k in range(max(0, i - 5), min(len(t6mp), i + 3)):
                print('    t6mp %s' % t6mp[k])
            return 1
    if len(port) != len(t6mp):
        print('length differs: port %d lines, t6mp %d' % (len(port), len(t6mp)))
        return 1
    print('gsc vm oracle: %s: %d lines (%d opcodes) identical' % (os.path.basename(a.scenario), len(t6mp), ops))
    return 0


if __name__ == '__main__':
    sys.exit(main())
