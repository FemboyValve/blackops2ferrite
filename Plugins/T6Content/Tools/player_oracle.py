#!/usr/bin/env python3
"""
Oracle for the player-state builtins (Docs/T6PlayerBuiltins.md): runs t6mp's own player methods (cdecl (scr_entref_t,
inst), the handlers of Source/BlackOps2CSharp/Server/GPlayerBuiltins.cs / GPlayerLink.cs) in unicorn on a hand-built script
stack and a hand-built game world, and prints what each leaves behind: the value pushed or the script error text, and the
bytes the handler changed in the watched game memory. The C# suite `BlackOps2CSharpTests hud <install> playeroracle` replays
the same cases through the port (Server/GPlayerOracle.g.cs is this script's --emit-cs output) and compares byte for byte.

The world (also built by the suite's ResetWorld): g_entities 021ef7c0 (0x31c each) entities 0..23 zeroed with s.number = n and
r.inuse = 1; entities 0 and 1 are players (eType 1) whose client is g_clients 02370ba0 + n * 0x57f8 with ps.clientNum = n;
level.clients 02366b80 = g_clients, level.maxclients 02366bc8 = 18, level.time 02367318 = 5000, level.bots 02366bb4 = 0. A case
patches more of it (the playerState members it reads). The dvar player_standingViewHeight (029e... global 0324f824) is a
fake int dvar of 60, the registration default. The FPU is as the process starts it (x87 control word 0x27f, MXCSR 0x1f80).

Cases that need other game systems (weapon definitions, temp entities, entity objects as parameters, the bgs thread data) are
not here; the suite covers those by hand-derived expectations.

Usage: python Tools/player_oracle.py [--t6mp PATH] [--list] [--emit-cs PATH]
"""
import argparse
import hashlib
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_builtins_oracle as o  # noqa: E402
import gsc_strings_oracle as base  # noqa: E402

ENTITIES = 0x21ef7c0
ENTITY_SIZE = 0x31c
ENTITY_COUNT = 24
CLIENTS = 0x2370ba0
CLIENT_SIZE = 0x57f8
CLIENT_COUNT = 2
LEVEL = 0x2366b80
LEVEL_TIME = 0x2367318
LEVEL_MAXCLIENTS = 0x2366bc8
LEVEL_BOTS = 0x2366bb4
STANDING_VIEWHEIGHT_DVAR = 0x324f824
SVS_CLIENTS = 0x291c0c0                 # svs.clients: a pointer to the client_t array (0x4e180 each)
SVS_CLIENTS_BUFFER = 0x23000000
FAKE_DVAR = base.SCRATCH + 0x60000

# The watched memory: entities and clients the cases touch.
WATCH = [(ENTITIES + n * ENTITY_SIZE, ENTITY_SIZE) for n in range(ENTITY_COUNT)] + \
        [(CLIENTS + n * CLIENT_SIZE, CLIENT_SIZE) for n in range(CLIENT_COUNT)]


def u32(v):
    return struct.pack('<I', v & 0xffffffff)


def printf_with_precision(fmt, uc, argp):
    """gsc_builtins_oracle.printf_subset plus %.0f (the VS2010 CRT rounds a decimal tie away from zero) and a NULL %s ("(null)")."""
    import decimal
    out, i = [], 0
    while i < len(fmt):
        c = fmt[i]
        if c != '%':
            out.append(c)
            i += 1
            continue
        if fmt.startswith('%.0f', i):
            d = struct.unpack('<d', uc.mem_read(argp, 8))[0]
            argp += 8
            r = decimal.Decimal(d).quantize(decimal.Decimal(1), rounding=decimal.ROUND_HALF_UP)
            out.append(('-0' if d < 0 and r == 0 else '%d' % r))
            i += 4
            continue
        if fmt.startswith('%s', i) and struct.unpack('<I', uc.mem_read(argp, 4))[0] == 0:
            out.append('(null)')
            argp += 4
            i += 2
            continue
        # one ordinary conversion through the base implementation
        spec_end = i + 2
        piece = o_printf(fmt[i:spec_end], uc, argp)
        out.append(piece)
        argp += 8 if fmt[i + 1] in 'gf' else 4
        i = spec_end
    return ''.join(out)


o_printf = o.printf_subset
o.printf_subset = printf_with_precision


class Const:
    """A patch value that is the script string constant scr_const[name] as a 16-bit value (resolved by the suite the same way)."""
    def __init__(self, name):
        self.name = name


def ent(n, off):
    return ENTITIES + n * ENTITY_SIZE + off


def cl(n, off):
    return CLIENTS + n * CLIENT_SIZE + off


# ---- playerState members (t6mp client offsets) ----
PS_PM_FLAGS, PS_WEAP_FLAGS, PS_OTHER_FLAGS = 0xc, 0x10, 0x18
PS_EFLAGS, PS_EFLAGS2 = 0xfc, 0x100
PS_GROUND_ENTITY = 0xa4
PS_VIEWANGLES = 0x1f8
PS_WEAPONSTATE = 0x1d0
PS_WEAPON_POS_FRAC = 0x1e0
PS_VIEWHEIGHT_TARGET, PS_VIEWHEIGHT_CURRENT = 0x204, 0x208
PS_PRONE_DIRECTION = 0x464
PS_SPRINT = 0x4b8
PS_PERKS = 0x548
PS_ACTION_SLOT_TYPE, PS_ACTION_SLOT_PARAM = 0x550, 0x560
PS_UNPREDICTABLE_SEQ = 0x17c
CL_BUTTON_BITS, CL_BUTTONS_SINCE = 0x568c, 0x56a4
CL_FLAGS = 0x5684
CL_MOVESPEED = 0x54e0
CL_ENTERTIME = 0x54d0
CL_SPECTATOR = 0x5680
CL_NAME = 0x5534


def P(addr, fmt, *values):
    return (addr, struct.pack('<' + fmt, *values))


SCR_CONST = 0x24e5588


def scr_const_index(name):
    import re
    text = open(os.path.join(HERE, '..', 'Source', 'T6Content', 'Gsc', 'GscConsts.g.cs'), encoding='utf-8').read()
    for m in re.finditer(r'\((\d+), "([^"]*)", "([^"]*)"\)', text):
        if m.group(2) == name:
            return int(m.group(1))
    raise KeyError(name)


def C(addr, name):
    """A 16-bit script string constant (the entity's classname / targetname)."""
    return (addr, Const(name))


class PlayerOracle(o.Oracle):
    def __init__(self):
        super().__init__()
        uc = self.m.uc
        uc.mem_write(FAKE_DVAR + 0x10, u32(6))        # DVAR_TYPE_INT
        uc.mem_write(FAKE_DVAR + 0x18, u32(60))
        self.w32(STANDING_VIEWHEIGHT_DVAR, FAKE_DVAR)
        uc.mem_map(SVS_CLIENTS_BUFFER, 0x200000)
        self.w32(SVS_CLIENTS, SVS_CLIENTS_BUFFER)
        # The CEG tamper checks the handlers call (009a1790, 009a17b0, 0045f210, 0047e6a0) change no game state.
        for ceg in (0x9a1790, 0x9a17b0, 0x45f210, 0x47e6a0):
            uc.hook_add(o.UC_HOOK_CODE, self._return_zero, begin=ceg, end=ceg)
        self.m.call(0x5ca120)                       # Perks_CalculateStringHashes: bg_perkNameHashes

    def reset_world(self):
        uc = self.m.uc
        for addr, size in WATCH:
            uc.mem_write(addr, bytes(size))
        for n in range(ENTITY_COUNT):
            uc.mem_write(ent(n, 0), u32(n))
            uc.mem_write(ent(n, 0xfb), b'\1')
        for n in range(CLIENT_COUNT):
            uc.mem_write(ent(n, 0xd8), struct.pack('<H', 1))
            self.w32(ent(n, 0x154), CLIENTS + n * CLIENT_SIZE)
            self.w32(cl(n, 0x1a0), n)
        self.w32(LEVEL, CLIENTS)
        self.w32(LEVEL_TIME, 5000)
        self.w32(LEVEL_MAXCLIENTS, 18)
        self.w32(LEVEL_BOTS, 0)

    def patch_bytes(self, data):
        if isinstance(data, Const):
            return struct.pack('<H', self.m.u32(SCR_CONST + 2 * scr_const_index(data.name)) & 0xffff)
        return data

    def snapshot(self):
        uc = self.m.uc
        return [bytes(uc.mem_read(a, s)) for a, s in WATCH]

    def run_case(self, handler, entnum, vm_args, patches):
        m = self.m
        uc = m.uc
        self.reset_world()
        for addr, data in patches:
            uc.mem_write(addr, self.patch_bytes(data))
        before = self.snapshot()
        stack = o.VM_PUB + o.STACK
        self.w32(o.VM_PUB + o.MAXSTACK, stack + 2047 * 8)
        self.vec_next = o.VECTORS
        values = [self.value(k, v) for k, v in vm_args]
        top = stack
        for vtype, uval in reversed(values):
            top += 8
            self.w32(top, vtype)
            self.w32(top + 4, uval)
        self.w32(o.VM_PUB + o.TOP, top)
        self.w32(o.VM_PUB + o.OUTPARAM, len(values))
        self.w32(o.VM_PUB + o.INPARAM, 0)
        self.error = None
        self.w32(o.VAR_PUB + 8, 0)
        self.w32(o.VAR_PUB + 0xc, 0)
        m.call(handler, (entnum, 0))
        if self.error is not None:
            result = 'error:%s' % self.error
        elif m.u32(o.VM_PUB + o.INPARAM) != 1:
            result = 'none'
        else:
            t = m.u32(o.VM_PUB + o.TOP)
            result = o.fmt_value(m, m.u32(t), m.u32(t + 4))
        after = self.snapshot()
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
        return result, diff(before, after)


def diff(before, after):
    """The changed byte runs of the watched regions as 'address:hex' (runs separated by a gap of unchanged bytes)."""
    runs = []
    for (addr, size), b, a in zip(WATCH, before, after):
        i = 0
        while i < size:
            if b[i] == a[i]:
                i += 1
                continue
            j = i
            while j < size and b[j] != a[j]:
                j += 1
            runs.append('%x:%s' % (addr + i, a[i:j].hex()))
            i = j
    return ' '.join(runs)


def cases():
    """(name, handler address, entity number, vm args [(kind, value)], patches)."""
    F, I, S, V = 'f', 'i', 's', 'v'
    out = []

    def add(name, handler, entnum, args=(), patches=()):
        out.append((name, handler, entnum, list(args), list(patches)))

    # buttons: (handler, dword, bit)
    for name, handler, dword, bit in (('attackbuttonpressed', 0x0053c480, 0, 31), ('meleebuttonpressed', 0x00580800, 0, 29),
                                      ('jumpbuttonpressed', 0x004817f0, 0, 21), ('fragbuttonpressed', 0x006db910, 0, 17),
                                      ('secondaryoffhandbuttonpressed', 0x0050b310, 0, 16),
                                      ('actionslotfourbuttonpressed', 0x005f3840, 1, 15), ('inventorybuttonpressed', 0x00665780, 1, 10)):
        add(name, handler, 0)
        add(name, handler, 0, patches=[P(cl(0, CL_BUTTON_BITS + 4 * dword), 'I', 1 << bit)])
        add(name, handler, 0, patches=[P(cl(0, CL_BUTTONS_SINCE + 4 * dword), 'I', 1 << bit)])
        add(name, handler, 0, patches=[P(cl(0, CL_BUTTON_BITS + 4 * dword), 'I', 0xffffffff ^ (1 << bit)),
                                       P(cl(0, CL_BUTTONS_SINCE + 4 * dword), 'I', 0xffffffff ^ (1 << bit))])
        add(name, handler, 0, patches=[P(cl(0, CL_BUTTON_BITS + 4 * (1 - dword)), 'I', 0xffffffff)])
        add(name, handler, 100)            # not a player
        add(name, handler, 0x10000)        # not an entity

    # weapon states
    for name, handler in (('isfiring', 0x00821c10), ('ismeleeing', 0x00821cc0), ('isthrowinggrenade', 0x00821ea0),
                          ('isreloading', 0x00821df0)):
        for s in range(0, 0x44):
            add(name, handler, 0, patches=[P(cl(0, PS_WEAPONSTATE), 'I', s)])

    # flag tests
    for v in (0, 2, 0x40000, 0x40002, 0x1, 0xfffbfffd, 0xffffffff):
        add('isusingoffhand', 0x004234c0, 0, patches=[P(cl(0, PS_WEAP_FLAGS), 'I', v)])
    for v in (0, 2, 0x10000000, 0x10000002, 1, 0xefffffd, 0xffffffff):
        add('isremotecontrolling', 0x00825720, 0, patches=[P(cl(0, PS_EFLAGS2), 'I', v)])
    for v in (0, 4, 8, 0xc, 0xfffffff3, 0xffffffff):
        add('isonladder', 0x0041f4e0, 0, patches=[P(cl(0, PS_PM_FLAGS), 'I', v)])
        add('ismantling', 0x00633430, 0, patches=[P(cl(0, PS_PM_FLAGS), 'I', v)])
    for v in (0, 0x40, 0xffffffbf, 0xffffffff):
        add('isempjammed', 0x00846ee0, 0, patches=[P(cl(0, PS_OTHER_FLAGS), 'I', v)])
    add('isempjammed', 0x00846ee0, 100)
    add('issprinting', 0x00859010, 100)
    for start, end in ((0, 0), (0, 5), (5000, 4000), (5000, 5000), (4000, 5000), (1, -1), (-1, 1)):
        add('issprinting', 0x00859010, 0, patches=[P(cl(0, PS_SPRINT + 8), 'ii', start, end)])

    # isonground
    for flags in (0, 0x100, 0x200, 0x300, 0x4000, 0x8000):
        for ground in (0x3ff, 0x3fe, 5, 0):
            for args in ((), ((I, 0),), ((I, 1),)):
                add('isonground', 0x00858e80, 0, args, [P(cl(0, PS_EFLAGS), 'I', flags), P(cl(0, PS_GROUND_ENTITY), 'i', ground)])
    for ground in (0x3ff, 0x3fe, 7, 0):
        for args in ((), ((I, 1),)):
            add('isonground', 0x00858e80, 20, args, [P(ent(20, 0xda), 'H', ground)])

    # float readers
    for v in (0.0, 0.75, 1.0, -2.5, 60.0):
        add('playerads', 0x004a8ad0, 0, patches=[P(cl(0, PS_WEAPON_POS_FRAC), 'f', v)])
        add('getplayerviewheight', 0x00825630, 0, patches=[P(cl(0, PS_VIEWHEIGHT_CURRENT), 'f', v)])
        add('getmovespeedscale', 0x00848ff0, 0, patches=[P(cl(0, CL_MOVESPEED), 'f', v)])
    for v in (0.0, 0.5, 1.0, 1.3, -1.0, 1e10, 3.4e38):
        add('setmovespeedscale', 0x00848fc0, 0, [(F, v)])
    add('setmovespeedscale', 0x00848fc0, 0, [(I, 2)])
    add('getmovespeedscale', 0x00848ff0, 20, patches=[P(ent(20, 0x134), '3f', 1.4, -2.6, 100.0)])
    add('getmovespeedscale', 0x00848ff0, 20, patches=[P(ent(20, 0x134), '3f', 0.5, -0.5, 1.5)])
    add('getmovespeedscale', 0x00848ff0, 0x10000)

    # sprint
    for name, handler in (('setsprintduration', 0x005dd890), ('setsprintcooldown', 0x004afe30)):
        for v in (0.0, 1.0, 4.0, 1.2345, 0.001, 16382.999, 16383.0, 16384.0, 99999.0, -0.0001, -1.0, 3.4e38):
            add(name, handler, 0, [(F, v)])
        add(name, handler, 100, [(F, 1.0)])

    # flags
    for v in (0, 1, 2, -1):
        for flags in (0, 4, 8, 0xffffffff):
            add('freezecontrols', 0x00827c10, 0, [(I, v)], [P(cl(0, CL_FLAGS), 'I', flags)])
    for flags in (0, 4, 8, 12, 0xffffffff):
        add('disableusability', 0x00827d90, 0, patches=[P(cl(0, CL_FLAGS), 'I', flags)])
        add('enableusability', 0x00827e00, 0, patches=[P(cl(0, CL_FLAGS), 'I', flags)])
    add('disabledeathstreak', 0x00827f90, 0)
    add('disabledeathstreak', 0x00827f90, 100)
    add('disabledeathstreak', 0x00827f90, 0x10000)
    for flags in (0, 0x40000, 0xffffffff, 0x12345678):
        for v in (0, 1, 7):
            add('allowsprint', 0x005b2120, 0, [(I, v)], [P(cl(0, PS_PM_FLAGS), 'I', flags)])
    for flags in (0, 0x1000, 0xffffffff):
        add('gpsjammeractive', 0x0061aaf0, 0, patches=[P(cl(0, PS_EFLAGS2), 'I', flags)])
        add('gpsjammerinactive', 0x006fa2b0, 0, patches=[P(cl(0, PS_EFLAGS2), 'I', flags)])
    add('gpsjammeractive', 0x0061aaf0, 100)
    add('setentertime', 0x00826fd0, 0, [(I, 12345)])
    add('setentertime', 0x00826fd0, 0, [(I, -1)])
    add('setentertime', 0x00826fd0, 100, [(I, 1)])

    # EMP: only the immune-perk and the unjammed-without-weapon paths need no weapon definitions
    for flags in (0, 0x40, 0xffffffff):
        add('setempjammed', 0x00846e20, 0, [(I, 1)], [P(cl(0, PS_PERKS + 4), 'I', 1), P(cl(0, PS_OTHER_FLAGS), 'I', flags), P(cl(0, PS_EFLAGS2), 'I', flags)])
        add('setempjammed', 0x00846e20, 0, [(I, 0)], [P(cl(0, PS_PERKS + 4), 'I', 1), P(cl(0, PS_OTHER_FLAGS), 'I', flags), P(cl(0, PS_EFLAGS2), 'I', flags)])
    add('setempjammed', 0x00846e20, 100, [(I, 1)])

    # entity flags
    for flags in (0, 0x200, 0xffffffff):
        for v in (0, 1):
            add('sethintlowpriority', 0x0084bce0, 20, [(I, v)], [P(ent(20, 0x188), 'I', flags)])
    for flags in (0, 0x2000, 0xffffffff):
        add('laseron', 0x0084adf0, 20, patches=[P(ent(20, 8), 'I', flags)])
        add('laseroff', 0x0084ae10, 20, patches=[P(ent(20, 8), 'I', flags)])
    for v in (0, 3, 255, 256, -1):
        add('setdamagestage', 0x0083cb10, 20, [(I, v)])
    add('setdamagestage', 0x0083cb10, 0x10000, [(I, 1)])
    add('enableaimassist', 0x005bcc70, 20)
    add('enableaimassist', 0x005bcc70, 20, patches=[P(ent(20, 0xf9), 'B', 1), P(ent(20, 4), 'I', 0x11)])
    add('enableaimassist', 0x005bcc70, 20, patches=[P(ent(20, 0x158), 'I', 1)])
    add('enableaimassist', 0x005bcc70, 20, patches=[P(ent(20, 0x168), 'I', 1)])
    for v in (0, 1, 5):
        for flags in (0, 0x400, 0xffffffff):
            add('allowtacticalinsertion', 0x008494e0, 20, [(I, v)], [P(ent(20, 0x188), 'I', flags)])
    add('depthofplayerinwater', 0x0084f3f0, 0, patches=[P(cl(0, 0x5b8), 'i', 3)])

    # stance
    for flags in (0, 1, 2, 3, 0xfffffffc, 0xffffffff):
        add('getstance', 0x0084b8b0, 0, patches=[P(cl(0, PS_PM_FLAGS), 'I', flags)])
    add('getstance', 0x0084b8b0, 20)
    for stance in ('stand', 'crouch', 'prone', 'bogus', ''):
        for flags in (0, 1, 2, 3, 0xffffffff):
            for seq in (0, 1, 3, 255, 0x1234):
                add('setstance', 0x0084b7a0, 0, [(S, stance)],
                    [P(cl(0, PS_PM_FLAGS), 'I', flags), P(cl(0, PS_UNPREDICTABLE_SEQ), 'h', seq), P(cl(0, PS_VIEWANGLES + 4), 'f', 123.5)])
    add('setstance', 0x0084b7a0, 20, [(S, 'stand')])

    # view angles
    for angles in ((0, 0, 0), (0, 90, 0), (30, 45, 10), (-85, 270, 0), (89.9, 359.9, 33), (12.5, -170, -20), (0.001, 0.002, 0)):
        add('getplayerangles', 0x00822850, 0, patches=[P(cl(0, PS_VIEWANGLES), '3f', *angles)])
    add('getplayerangles', 0x00822850, 100)
    # setplayerangles needs the usercmd for the delta angles: pure memory
    for angles in ((0, 0, 0), (10, 20, 30), (-89, 359, 1), (45.5, -45.5, 0)):
        for tag in (0, 1):
            add('setplayerangles', 0x008227c0, 0, [(V, angles)], [P(ent(0, 0x2a4), 'I', tag), P(ent(0, 0x140), '3f', 7.0, 8.0, 9.0)])

    # getshootatpos on a plain entity
    for angles in ((0, 0, 0), (0, 90, 0), (30, 45, 10), (-45, 200, 77)):
        add('getshootatpos', 0x00856290, 20, patches=[P(ent(20, 0x140), '3f', *angles), P(ent(20, 0x134), '3f', 100.0, 200.0, 300.0),
                                                      P(ent(20, 0x100), '3f', -16.0, -16.0, 0.0), P(ent(20, 0x10c), '3f', 16.0, 16.0, 72.0)])
        add('getshootatpos', 0x00856290, 20, patches=[P(ent(20, 0x140), '3f', *angles), P(ent(20, 0x134), '3f', -5.5, 6.25, 7.125),
                                                      P(ent(20, 0x100), '3f', 0.0, 0.0, 0.0), P(ent(20, 0x10c), '3f', 10.0, 20.0, 60.0)])

    # action slots (altmode / nightvision / clear / errors; the weapon form needs weapon definitions)
    for slot in (-1, 0, 1, 2, 3, 4, 5):
        for kind in ('altmode', 'nightvision', '', 'bogus', 'ALTMODE'):
            add('setactionslot', 0x00828db0, 0, [(I, slot), (S, kind)],
                [P(cl(0, PS_ACTION_SLOT_TYPE), '4i', 9, 9, 9, 9), P(cl(0, PS_ACTION_SLOT_PARAM), '4i', 7, 7, 7, 7)])
    add('setactionslot', 0x00828db0, 0, [(I, 1), (S, 'weapon'), (S, 'no_such_weapon_mp')])

    # linked view switches
    for tag in (0, 0x77):
        for lf in (0, 2, 4, 6, 0xffffffff):
            add('playerlinkedoffsetenable', 0x008445f0, 0, patches=[P(ent(0, 0x2a4), 'I', tag), P(cl(0, 0x484), 'I', lf)])
            for v in (0, 1, 9):
                add('playerlinkedsetusebaseangleforviewclamp', 0x008446f0, 0, [(I, v)], [P(ent(0, 0x2a4), 'I', tag), P(cl(0, 0x484), 'I', lf)])
    add('playerlinkedoffsetenable', 0x008445f0, 100)

    # misc
    for mask_flags in (0, 0xffffffff, 0x2000000):
        for v in (0, 1):
            add('setplacementhint', 0x00829fd0, 0, [(I, v)], [P(cl(0, PS_WEAP_FLAGS), 'I', mask_flags), P(cl(0, PS_WEAP_FLAGS + 4), 'I', 0x55)])
    for v in (0, 1, 5, -3):
        add('setoffhandvisible', 0x008289c0, 0, [(I, v)])
    for team in ('axis', 'allies', 'team3', 'team8', 'spectator', 'none', 'free', 'neutral', 'freelook', 'localplayers', 'bogus'):
        for v in (0, 1):
            for cur in (0, 0xffffffff, 0x5a5):
                add('allowspectateteam', 0x008285b0, 0, [(S, team), (I, v)], [P(cl(0, 0x54e8), 'I', cur)])
    # perks: the playerState bits (client + 0x548) and the clientState copy (client + 0x5594)
    perk_names = ('specialty_armorvest', 'specialty_immuneemp', 'specialty_shellshock', 'specialty_unlimitedsprint',
                  'SPECIALTY_FASTRELOAD', 'specialty_additionalprimaryweapon', 'specialty_nonexistent', '')
    for perks in ((0, 0), (0xffffffff, 0xffffffff), (0x12345678, 0x9abcdef0)):
        for name in perk_names:
            patches = [P(cl(0, 0x548), '2I', *perks), P(cl(0, 0x5594), '2I', *perks)]
            add('setperk', 0x008293b0, 0, [(S, name)], patches)
            add('unsetperk', 0x00829630, 0, [(S, name)], patches)
    for name in perk_names:
        if name in ('specialty_nonexistent', ''):
            add('hasperk', 0x00829480, 0, [(S, name)])
        # (a perk the playerState lacks reads the weapon in hand: weapon definitions, covered by the rig suite)
        for bits in ((0xffffffff, 0xffffffff),):
            add('hasperk', 0x00829480, 0, [(S, name)], [P(cl(0, 0x548), '2I', *bits)])
    for perks in ((0, 0), (0xffffffff, 0xffffffff), (0x12345678, 0x9abcdef0)):
        add('clearperks', 0x008296f0, 0, patches=[P(cl(0, 0x548), '2I', *perks), P(cl(0, 0x5594), '2I', *perks)])
    add('clearperks', 0x008296f0, 100)
    add('setperk', 0x008293b0, 100, [(S, 'specialty_armorvest')])
    for flags in (0, 0x200, 0xffffffff):
        add('spawnprotectionactive', 0x0041dd60, 0, patches=[P(cl(0, PS_EFLAGS2), 'I', flags)])
        add('spawnprotectioninactive', 0x006c1a30, 0, patches=[P(cl(0, PS_EFLAGS2), 'I', flags)])
    add('spawnprotectionactive', 0x0041dd60, 100)
    add('spawnprotectioninactive', 0x006c1a30, 0x10000)
    # detachall on a player: the attach tables are cleared (no tag strings set: nothing to release)
    add('detachall', 0x00845010, 0, patches=[P(ent(0, 0x2ac), '19H', *range(1, 20)), P(ent(0, 0x180), 'I', 0xffffffff)])
    add('detachall', 0x00845010, 1, patches=[P(ent(1, 0x180), 'I', 5)])

    # entities with a classname (the error messages print it)
    noclass = C(ent(20, 0x176), 'noclass')
    add('getmovespeedscale', 0x00848ff0, 20, patches=[noclass, P(ent(20, 0x134), '3f', 1.5, -0.5, 0.5)])
    add('getmovespeedscale', 0x00848ff0, 20, patches=[noclass, C(ent(20, 0x17a), 'axis'), P(ent(20, 0x134), '3f', 1234.4, -2.5, 3.5)])
    add('setmovespeedscale', 0x00848fc0, 20, [(F, 1.0)], [noclass])

    # turret fire: the turret info's flags (+8) live in client 1's playerState scratch
    turret = cl(1, 0x100)
    add('startfiring', 0x0084ae70, 20, patches=[noclass])
    for flags in (0, 4, 0xffffffff):
        add('startfiring', 0x0084ae70, 20, patches=[noclass, P(ent(20, 0x160), 'I', turret), P(turret + 8, 'I', flags)])
        add('stopfiring', 0x0084aed0, 20, patches=[noclass, P(ent(20, 0x160), 'I', turret), P(turret + 8, 'I', flags)])
    add('stopfiring', 0x0084aed0, 20, patches=[noclass])

    # setdamagestage: a script_vehicle entity
    for v in (0, 3, 255, 256, -1):
        add('setdamagestage', 0x0083cb10, 20, [(I, v)], [C(ent(20, 0x176), 'script_vehicle'), P(ent(20, 0x168), 'I', 0x1234)])
    add('setdamagestage', 0x0083cb10, 20, [(I, 1)], [C(ent(20, 0x176), 'script_vehicle')])
    # takeplayercontrol: vehicles and their owners
    add('takeplayercontrol', 0x006f0da0, 20)
    add('takeplayercontrol', 0x006f0da0, 20, patches=[C(ent(20, 0x176), 'script_vehicle')])
    for owner in (0, 1, 2):
        add('takeplayercontrol', 0x006f0da0, 20, patches=[C(ent(20, 0x176), 'script_vehicle'), P(ent(20, 0x168), 'I', 0x1234),
                                                          P(ent(20, 0x14c), 'H', owner), P(cl(0, 0x14c), 'I', 5), P(cl(1, 0x14c), 'I', 6)])
    add('takeplayercontrol', 0x006f0da0, 0x10000)

    # face events: the entity event ring (an entity and a player)
    for face in ('face_casual', 'face_alert', 'face_cqb', 'face_running', 'face_shoot_single', 'face_shoot_burst', 'face_melee',
                 'face_react', 'face_talk', 'face_talk_long', 'face_pain', 'face_death', 'face_nothing', 'axis'):
        for seq in (0, 1, 3, 0xff):
            add('sendfaceevent', 0x00853230, 20, [(S, face)], [P(ent(20, 0xf0), 'H', seq)])
        add('sendfaceevent', 0x00853230, 0, [(S, face)], [P(cl(0, PS_UNPREDICTABLE_SEQ), 'h', 2)])
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe'))
    ap.add_argument('--list', action='store_true')
    ap.add_argument('--emit-cs', default=None)
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    oracle = PlayerOracle()
    lines, rows = [], []
    for name, handler, entnum, args, patches in cases():
        try:
            result, changed = oracle.run_case(handler, entnum, args, patches)
        except Exception as e:
            from unicorn.x86_const import UC_X86_REG_EIP
            print('CASE FAILED', name, hex(handler), entnum, args, 'eip', hex(oracle.m.uc.reg_read(UC_X86_REG_EIP)), e)
            raise
        patch_text = ' '.join('%x:%s' % (addr, ('#' + data.name) if isinstance(data, Const) else data.hex()) for addr, data in patches)
        lines.append('%s(%s) ent=%d [%s] -> %s | %s' % (name, o.fmt_args(args) if hasattr(o, 'fmt_args') else
                                                         ', '.join(o.fmt_arg(k, v) for k, v in args), entnum, patch_text, result, changed))
        rows.append((name, handler, entnum, [o.arg_token(k, v) for k, v in args], patch_text, result, changed))
    if a.list:
        print('\n'.join(lines))
    digest = hashlib.sha1('\n'.join(lines).encode()).hexdigest()
    print('player %d cases sha1 %s' % (len(lines), digest))
    if a.emit_cs:
        out = ['// <auto-generated>',
               "// Tools/player_oracle.py --emit-cs: t6mp's own player methods on these parameters and worlds (unicorn).",
               '// Do not edit; regenerate.',
               '// </auto-generated>',
               'namespace T6.Game;',
               '',
               'internal static class PlayerOracle',
               '{',
               '    public const string Sha1 = "%s";' % digest,
               '',
               '    /// <summary>(builtin, handler, entity number, arguments, patches "address:hex ..." applied to the base world, result, changed '
               'bytes "address:hex ...").</summary>',
               '    public static readonly (string Name, uint Handler, int Entity, string[] Args, string Patches, string Result, string Changed)[] Cases =',
               '    [']
        for name, handler, entnum, args, patch_text, result, changed in rows:
            out.append('        (%s, 0x%08x, %d, [%s], "%s", %s, "%s"),' % (o.cs_literal(name), handler, entnum,
                                                                         ', '.join(o.cs_literal(x) for x in args), patch_text,
                                                                         o.cs_literal(result), changed))
        out += ['    ];', '}']
        open(a.emit_cs, 'w', encoding='utf-8', newline='\n').write('\n'.join(out) + '\n')


if __name__ == '__main__':
    main()
