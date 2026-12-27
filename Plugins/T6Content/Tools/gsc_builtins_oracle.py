#!/usr/bin/env python3
"""
Oracle for the GSC VM lane E (Docs/T6GscVmContract.md, "common builtins"): calls t6mp's own builtin handlers (the
addresses of Source/T6Content/Gsc/GscBuiltins.g.cs) in unicorn on a hand-built script stack and prints what each
returns, so `T6ContentTests gsc-builtins` can run the same cases through the C# transcriptions and compare.

The stack: gScrVmPub[0] (t6mp 02e1a5d0, stride 0x42a8: maxstack +4, top +0x10, inparamcount +0x18, outparamcount
+0x1c, stack[2048] +0x2a0; VariableValue = type +0, u +4). A case pushes its parameters so that parameter 0 is at top
(Scr_Get*(inst, i) reads top - i), sets outparamcount = the count and inparamcount = 0, calls the handler, and reads
the result the handler pushed (inparamcount 1: the VariableValue at top). A script error (Scr_ErrorInternal 008f3ef0)
stops the case and prints the error message (error_message 02e27c70). Strings are script strings (SL_GetString,
lane A's SL_GetStringOfSize 00608260) and print as their text; vectors are three floats behind a fake refcounted
header outside the memory tree; floats print as their bits (x87 note below).

Output: one line per case, `name(args) -> result`, then the sha1 of all lines. `--list` prints the lines.

x87: several handlers compute on the FPU (fsin / fcos / fptan / fpatan / fsqrt / fyl2x, 80-bit intermediates);
unicorn's x87 transcendentals come from the host's libm (QEMU), not the retail silicon, so the oracle is exact for
the arithmetic ones and approximate for the transcendental ones; the test compares those with a 1-ulp tolerance and
says so.

Usage: python Tools/gsc_builtins_oracle.py --tables TABLES.json [--t6mp PATH] [--list] [--emit-cs PATH]
(TABLES.json: T6ContentTests gsc-builtins <install> --dump-tables=TABLES.json, the install's string tables.)
"""
import argparse
import hashlib
import json
import os
import struct
import sys

from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_FPCW, UC_X86_REG_MXCSR

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_strings_oracle as base  # noqa: E402

VM_PUB = 0x2e1a5d0
VARGLOB = 0x2e1a100          # gScrVarGlob[0]: +0 objectVariableValue (8 each), +0x80 children (8), +0x180 values (0x1c)
PMEM = 0x4e59e0              # PMem_AllocNamed: bump memory (the pools Scr_InitVariables allocates)
PMEM_BASE = 0x30000000
VAR_PUB = 0x2e1a500
VAR_UNDEFINED = 0
MAXSTACK, TOP, INPARAM, OUTPARAM, STACK = 4, 0x10, 0x18, 0x1c, 0x2a0
SCR_ERROR_INTERNAL = 0x8f3ef0
ERROR_MESSAGE = 0x2e27c70
VECTORS = base.SCRATCH + 0x8000
VA = 0x539660
COM_SPRINTF = 0x41aa60
SYS_MILLISECONDS = 0x5bd480
VA_BUFFER = base.SCRATCH + 0xc000
VALUE_SCRATCH = base.SCRATCH + 0xe000
SESSION_MODE_STATE = 0x2562ac4
STRINGTABLE_GET_ASSET = 0x519f20     # StringTable_GetAsset_FastFile(name, &table)
TABLES = 0x24000000                  # the string tables placed from --tables
TABLES_SIZE = 0x01000000
GAME_MODE_STATE = 0x2560890
# The dvar builtins' cases print the named dvar afterwards (flags, type, Dvar_GetVariantString).
DVAR_BUILTINS = ('setdvar', 'setdvarint', 'makedvarserverinfo')


def printf_subset(fmt, uc, argp):
    """%d %i %u %s %g %f %c %% (cdecl varargs, doubles for %g / %f) the way the MSVC CRT prints them."""
    out, i = [], 0
    while i < len(fmt):
        c = fmt[i]
        if c != '%':
            out.append(c)
            i += 1
            continue
        spec = fmt[i + 1]
        i += 2
        if spec == '%':
            out.append('%')
        elif spec in 'di':
            out.append(str(struct.unpack('<i', uc.mem_read(argp, 4))[0]))
            argp += 4
        elif spec == 'u':
            out.append(str(struct.unpack('<I', uc.mem_read(argp, 4))[0]))
            argp += 4
        elif spec == 'c':
            out.append(chr(uc.mem_read(argp, 1)[0]))
            argp += 4
        elif spec == 's':
            a = struct.unpack('<I', uc.mem_read(argp, 4))[0]
            out.append(bytes(uc.mem_read(a, 0x400)).split(b'\0')[0].decode('latin1'))
            argp += 4
        elif spec in 'gf':
            d = struct.unpack('<d', uc.mem_read(argp, 8))[0]
            out.append(base.msvc_g(d) if spec == 'g' else '%f' % d)
            argp += 8
        else:
            raise RuntimeError('va format %r' % fmt)
    return ''.join(out)

VAR_STRING, VAR_ISTRING, VAR_VECTOR, VAR_FLOAT, VAR_INTEGER = 2, 3, 4, 6, 7
TYPE_NAMES = {0: 'undefined', 2: 'string', 3: 'istring', 4: 'vector', 6: 'float', 7: 'int'}


class ScriptError(Exception):
    pass


def f32(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


def cases():
    """(builtin name, [(type, python value)]) — the same list GscBuiltinsCommand.cs builds."""
    F, I, S, V = 'f', 'i', 's', 'v'
    out = []
    floats = [0.0, -0.0, 0.5, -1.25, 1.0, 45.0, 90.0, 180.0, 270.0, 359.9, -720.5, 1e-7, 3.4e38, 12345.678, -0.333333]
    for name in ('sin', 'cos', 'tan', 'asin', 'acos', 'atan', 'int', 'float', 'floor', 'ceil', 'sqrt', 'log',
                 'absangleclamp180', 'absangleclamp360', 'getminbitcountfornum'):
        for x in floats:
            out.append((name, [(F, x)]))
        for x in (0, 1, -1, 7, -300, 1000000, 2147483647, -2147483648):
            out.append((name, [(I, x)]))
    for name in ('min', 'max', 'pow'):
        for a, b in ((1.0, 2.0), (-3.5, 2.0), (2.0, 0.5), (0.0, 0.0), (10.0, -1.0), (1e10, 3.0)):
            out.append((name, [(F, a), (F, b)]))
        out.append((name, [(I, 3), (I, 5)]))
        out.append((name, [(I, -4), (F, 2.5)]))
    for a, b, t in ((0.0, 10.0, 0.25), (-5.0, 5.0, 1.5), (1.0, 1.0, 0.3)):
        out.append(('lerpfloat', [(F, a), (F, b), (F, t)]))
    vecs = [(0.0, 0.0, 0.0), (1.0, 2.0, 3.0), (-4.5, 0.25, 100.0), (1e3, -1e3, 0.5), (0.3, 0.3, 0.3)]
    for a in vecs:
        for name in ('length', 'lengthsquared', 'vectornormalize', 'absangleclamp180'):
            if name != 'absangleclamp180':
                out.append((name, [(V, a)]))
        for b in vecs:
            for name in ('distance', 'distance2d', 'distance2dsquared', 'distancesquared', 'vectordot', 'vectorcross',
                         'combineangles'):
                out.append((name, [(V, a), (V, b)]))
            out.append(('vectorlerp', [(V, a), (V, b), (F, 0.4)]))
            out.append(('lerpvector', [(V, a), (V, b), (F, 0.4)]))
            out.append(('closer', [(V, a), (V, b), (V, (1.0, 1.0, 1.0))]))
            out.append(('anglelerp', [(F, a[0]), (F, b[1]), (F, 0.5)]))
    for p in ((0.0, 0.0, 0.0), (5.0, 5.0, 0.0), (-3.0, 7.0, 2.0)):
        out.append(('vectorfromlinetopoint', [(V, (0.0, 0.0, 0.0)), (V, (10.0, 0.0, 0.0)), (V, p)]))
        out.append(('pointonsegmentnearesttopoint', [(V, (0.0, 0.0, 0.0)), (V, (10.0, 0.0, 0.0)), (V, p)]))
        out.append(('rotatepoint', [(V, p), (V, (30.0, 45.0, 10.0))]))
    # Angle sets for the axis / quaternion builtins: gimbal pitches (+-90), rolls on both sides, wraps past 180, and
    # the quaternion branches (trace near -1 picks each of AxisToQuat's later candidates).
    angles = [(0.0, 0.0, 0.0), (30.0, 45.0, 10.0), (90.0, 0.0, 0.0), (-90.0, 30.0, 0.0), (0.0, 180.0, 0.0),
              (0.0, 0.0, 180.0), (180.0, 0.0, 0.0), (0.0, 90.0, 180.0), (45.0, -135.0, -60.0), (-10.5, 270.0, 95.0),
              (170.0, 350.0, -170.0), (89.9, 12.0, -45.0), (1e-3, -1e-3, 720.25), (60.0, 60.0, 60.0)]
    for a in angles:
        for b in angles:
            out.append(('combineangles', [(V, a), (V, b)]))
        for p in ((1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (-3.0, 7.0, 2.0), (1000.0, -250.5, 64.0)):
            out.append(('rotatepoint', [(V, p), (V, a)]))
    # Arrays: built by t6mp's own pushes (Oracle.array); the in-place builtins are checked through the array's state
    # after the call. Elements are (string key or None, kind, value).
    A = 'a'
    empty = []
    ints = [(None, I, 1), (None, I, 2), (None, I, 3)]
    mixed = [(None, I, 1), (None, F, 2.5), (None, S, 'x'), (None, V, (1.0, 2.0, 3.0)), (None, I, 1), (None, S, 'x')]
    keyed = [('a', I, 1), ('b', I, 2), ('c', S, 'z')]
    both = [(None, I, 10), ('k', I, 20), (None, I, 30)]
    arrays = [empty, ints, mixed, keyed, both]
    for arr in arrays:
        for name in ('getarraykeys', 'getfirstarraykey', 'getlastarraykey', 'arraycopy'):
            out.append((name, [(A, arr)]))
        for key in ((I, 0), (I, 1), (I, 2), (I, 5), (S, 'a'), (S, 'b'), (S, 'k'), (S, 'nope'), (F, 1.0)):
            out.append(('getnextarraykey', [(A, arr), key]))
            out.append(('getprevarraykey', [(A, arr), key]))
        for value in ((I, 1), (I, 2), (I, 20), (F, 2.5), (S, 'x'), (S, 'z'), (V, (1.0, 2.0, 3.0)), (I, 99)):
            out.append(('isinarray', [(A, arr), value]))
            out.append(('arrayremovevalue', [(A, arr), value]))
            out.append(('arrayremovevalue', [(A, arr), value, (I, 1)]))
            for index in (0, 1, 2, 3, 10):
                out.append(('arrayinsert', [(A, arr), value, (I, index)]))
        # Only existing integer keys (an appended element's key is the array's size then): retail removes a missing
        # key's child 0, which corrupts the pools.
        for index in range(len(arr)):
            if arr[index][0] is None:
                out.append(('arrayremoveindex', [(A, arr), (I, index)]))
                out.append(('arrayremoveindex', [(A, arr), (I, index), (I, 1)]))
        for arr2 in arrays:
            for dup, keep in ((0, 0), (1, 0), (0, 1), (1, 1)):
                out.append(('arraycombine', [(A, arr), (A, arr2), (I, dup), (I, keep)]))
    for name in ('getarraykeys', 'getfirstarraykey', 'getlastarraykey', 'arraycopy', 'isinarray', 'arrayremovevalue',
                 'getnextarraykey'):
        out.append((name, [(I, 5), (I, 1)]))
        out.append((name, [(S, 'x'), (I, 1)]))
        out.append((name, [(V, (1.0, 2.0, 3.0)), (I, 1)]))
    out.append(('arraycombine', [(A, ints), (I, 5), (I, 0), (I, 0)]))
    out.append(('array', []))
    out.append(('array', [(I, 1), (I, 2), (I, 3)]))
    out.append(('array', [(S, 'a'), (F, 1.5), (V, (1.0, 2.0, 3.0)), (A, ints)]))
    out.append(('array', [(I, 1), ('u', None), (I, 3)]))
    out.append(('array', [('u', None)]))
    # The constant stubs, gettime (level.time is 0 in both runs), the random stream (one sequence: every draw advances
    # t6mp's holdrand 00d51934 and the port's GscRandom from the same initial value, in the same case order), istring,
    # difftrack / difftrackangle.
    out.append(('spawnstruct', []))
    out.append(('resettimeout', []))
    for value in ((S, 'frame'), (I, 3), (F, 0.5), (V, (1.0, 2.0, 3.0))):
        out.append(('pixbeginevent', [value]))
        out.append(('pixmarker', [value]))
    for state in ((0, 0), (0, 4), (0, 0xff), (1, 0), (2, 0), (4, 4), (0x1f, 0)):
        out.append(('islocalgame', [], state))
        out.append(('issplitscreen', [], state))
    for name in ('isgodmode', 'ismp', 'is_pc', 'is_ps3', 'logstring', 'gettime'):
        out.append((name, [(I, 1)] if name in ('isgodmode', 'logstring') else []))
    for n in (1, 2, 7, 100, 32767, 32768, 1000000, 2147483647, 0, -5):
        out.append(('randomint', [(I, n)]))
    for x in (1.0, 0.5, 100.0, -3.0, 1e30, 0.0):
        out.append(('randomfloat', [(F, x)]))
    for lo, hi in ((0, 10), (-100, 100), (5, 6), (-2147483648, 2147483647), (3, 3), (10, 2)):
        out.append(('randomintrange', [(I, lo), (I, hi)]))
    for lo, hi in ((0.0, 1.0), (-5.5, 5.5), (100.0, 100.5), (1.0, 1.0), (2.0, -2.0), (-1e20, 1e20)):
        out.append(('randomfloatrange', [(F, lo), (F, hi)]))
    for w in ('', 'MENU_TEXT', 'hello'):
        out.append(('istring', [(S, w)]))
    out.append(('istring', [(I, 5)]))
    out.append(('istring', [(V, (1.0, 2.0, 3.0))]))
    for tgt, cur, rate, dt in ((10.0, 0.0, 1.0, 0.05), (10.0, 0.0, 100.0, 1.0), (0.0005, 0.0, 1.0, 1.0),
                               (-50.0, 30.0, 2.0, 0.1), (1.0, 1.0, 1.0, 1.0), (350.0, 10.0, 1.0, 0.1),
                               (10.0, 350.0, 3.0, 0.2), (-720.0, 45.0, 0.5, 0.5), (179.0, -179.0, 1.0, 0.25),
                               (540.0, 0.0, 1.0, 0.05), (90.0, 90.0005, 1.0, 1.0)):
        out.append(('difftrack', [(F, tgt), (F, cur), (F, rate), (F, dt)]))
        out.append(('difftrackangle', [(F, tgt), (F, cur), (F, rate), (F, dt)]))
    # Dvars (fresh names, one sequence: the dvar pools persist across cases in both runs).
    out.append(('setdvar', [(S, 'lanee_a'), (S, 'hello')]))
    out.append(('setdvar', [(S, 'lanee_a'), (S, 'world "quoted"')]))
    out.append(('setdvar', [(S, 'lanee_b'), (I, 42)]))
    out.append(('setdvar', [(S, 'lanee_c'), (F, 1.5)]))
    out.append(('setdvar', [(S, 'lanee c'), (S, 'x')]))
    out.append(('setdvar', [(S, 'lanee_d'), (V, (1.0, 2.0, 3.0))]))
    out.append(('setdvarint', [(S, 'lanee_e'), (I, 7)]))
    out.append(('setdvarint', [(S, 'lanee_e'), (I, -9)]))
    out.append(('setdvarint', [(S, 'lanee_a'), (I, 3)]))
    out.append(('setdvarint', [(S, 'lanee_f'), (S, '12')]))
    out.append(('makedvarserverinfo', [(S, 'lanee_g'), (S, 'v1')]))
    out.append(('makedvarserverinfo', [(S, 'lanee_g'), (S, 'v2')]))
    out.append(('makedvarserverinfo', [(S, 'lanee_a')]))
    out.append(('makedvarserverinfo', [(S, 'lanee_h')]))
    out.append(('makedvarserverinfo', [(S, 'bad-name'), (S, 'v')]))
    # istring values (Scr_ConstructMessageString's istring arm): setdvar / makedvarserverinfo with one and with
    # several value parameters, a bad reference, a plain string among them, an escape character, an over-long value.
    J = 'j'
    out.append(('setdvar', [(S, 'lanee_i1'), (J, 'MENU_TEXT')]))
    out.append(('setdvar', [(S, 'lanee_i2'), (J, 'MENU_TEXT'), (S, 'tail'), (J, 'A')]))
    out.append(('setdvar', [(S, 'lanee_i3'), (J, 'X')]))
    out.append(('setdvar', [(S, 'lanee_i4'), (J, 'bad ref')]))
    out.append(('setdvar', [(S, 'lanee_i5'), (J, 'OK_REF'), (S, 'a\x15b')]))
    out.append(('setdvar', [(S, 'lanee_i6'), (J, 'OK_REF'), (S, '')]))
    out.append(('setdvar', [(S, 'lanee_i5b'), (J, 'OK_REF'), (S, '\x15bad')]))
    out.append(('setdvar', [(S, 'lanee_i5c'), (J, 'OK_REF'), (S, '12\x16x')]))
    out.append(('setdvar', [(S, 'lanee_i5d'), (J, 'OK_REF'), (S, '12\x14')]))
    out.append(('setdvar', [(S, 'lanee_i7'), (J, 'A' * 300), (J, 'B' * 300), (J, 'C' * 300)]))
    out.append(('makedvarserverinfo', [(S, 'lanee_i8'), (J, 'MENU_TEXT'), (S, 'x')]))
    out.append(('makedvarserverinfo', [(S, 'lanee_i1'), (J, 'IGNORED')]))
    # Session and game-mode queries over sSessionModeState / sGameModeState.
    for session in (0, 1, 2, 4, 5, 8, 12, 0x1f):
        for name in ('sessionmodeisonlinegame', 'sessionmodeisprivateonlinegame', 'sessionmodeisprivate',
                     'sessionmodeissystemlink', 'sessionmodeiszombiesgame'):
            out.append((name, [], (session, 0)))
    for gamemode in (0, 1, 2, 0x40, 0x41, 0xff):
        for name in ('gamemodeisusingxp', 'gamemodeisusingstats'):
            out.append((name, [], (0, gamemode)))
        for mode in (0, 1, 2, 6, 7, 8, -1, 33):
            out.append(('gamemodeismode', [(I, mode)], (0, gamemode)))
    # String tables (--tables): by name and by core asset index, one to three keys, the row / column forms, the
    # istring form, a table with no cells, and the parameter-count error.
    gt, rank, maps, score = 'mp/gametypesTable.csv', 'mp/rankTable.csv', 'mp/mapsTable.csv', 'mp/scoreinfo.csv'
    for table in ((S, gt), (I, 11)):
        for key in ('tdm', 'TDM', 'dm', 'sd', 'nope', ''):
            for column in (0, 2, 7, 10, 11, -1):
                out.append(('tablelookup', [table, (I, 1), (S, key), (I, column)]))
            out.append(('tablelookuprownum', [table, (I, 1), (S, key)]))
            out.append(('tablelookupistring', [table, (I, 1), (S, key), (I, 2)]))
        out.append(('tablelookuprownum', [table, (I, 0), (S, 'maxnum_gametype')]))
        out.append(('tablelookuprownum', [table, (I, 11), (S, 'tdm')]))
        out.append(('tablelookuprownum', [table, (I, -1), (S, 'tdm')]))
    for row, column in ((0, 0), (3, 1), (3, 10), (41, 1), (42, 1), (-1, 0), (3, -1), (3, 11)):
        out.append(('tablelookupcolumnforrow', [(S, gt), (I, row), (I, column)]))
    for level in ('0', '1', '5', '54', '99'):
        out.append(('tablelookup', [(S, rank), (I, 0), (S, level), (I, 1)]))
        out.append(('tablelookup', [(S, rank), (I, 0), (S, level), (I, 1), (S, 'pfc2'), (I, 7)]))
        out.append(('tablelookup', [(S, rank), (I, 0), (S, level), (I, 4), (S, 'RANK_PFC'), (I, 6), (S, 'rank_pvc'), (I, 3)]))
    out.append(('tablelookup', [(S, maps), (I, 0), (S, 'mp_raid'), (I, 1)]))
    out.append(('tablelookup', [(S, maps), (I, 0), (S, 'MP_RAID'), (I, 3)]))
    out.append(('tablelookup', [(S, score), (I, 0), (S, 'kill'), (I, 11)]))
    out.append(('tablelookup', [(S, score), (I, 0), (S, 'assist_75'), (I, 1)]))
    out.append(('tablelookup', [(S, 'mp/lanee_missing.csv'), (I, 0), (S, 'x'), (I, 1)]))
    out.append(('tablelookuprownum', [(S, 'mp/lanee_missing.csv'), (I, 0), (S, 'x')]))
    out.append(('tablelookupcolumnforrow', [(S, 'mp/lanee_missing.csv'), (I, 0), (I, 0)]))
    out.append(('tablelookup', [(S, gt), (I, 1), (S, 'tdm')]))
    out.append(('tablelookup', [(S, gt), (I, 1), (S, 'tdm'), (I, 2), (I, 3)]))
    out.append(('tablelookup', [(F, 1.0), (I, 1), (S, 'tdm'), (I, 2)]))
    out.append(('tablelookuprownum', [(V, (1.0, 2.0, 3.0)), (I, 1), (S, 'tdm')]))
    for name in ('mp/statstable.csv', 'MP/GAMETYPESTABLE.CSV', 'mp/mtxitems.csv', 'mp/gametypestable', 'nope', ''):
        out.append(('tablelookupfindcoreasset', [(S, name)]))
    words = ['', 'Hello', 'hello world', 'MixedCASE_09', 'a,b,,c', 'tag_origin', 'ends_', '_starts']
    for w in words:
        out.append(('tolower', [(S, w)]))
        out.append(('toupper', [(S, w)]))
        out.append(('isstring', [(S, w)]))
        for d in (',', '_', ' '):
            out.append(('strtok', [(S, w), (S, d)]))
        for w2 in ('', 'o', 'CASE', 'tag'):
            out.append(('issubstr', [(S, w), (S, w2)]))
        for a, b in ((0, 3), (2, 5), (1, 1), (3, 100)):
            out.append(('getsubstr', [(S, w), (I, a), (I, b)]))
        out.append(('getsubstr', [(S, w), (I, 2)]))
    for name in ('isint', 'isfloat', 'isvec', 'isstring', 'isarray'):
        out.append((name, [(I, 5)]))
        out.append((name, [(F, 5.0)]))
        out.append((name, [(V, (1.0, 2.0, 3.0))]))
        out.append((name, [(S, 'x')]))
    return out


def fmt_value(m, vtype, u):
    if vtype == VAR_FLOAT:
        return 'float:%08x' % u
    if vtype == VAR_INTEGER:
        return 'int:%d' % struct.unpack('<i', struct.pack('<I', u))[0]
    if vtype in (VAR_STRING, VAR_ISTRING):
        text = bytes(m.uc.mem_read(base.NODES + u * 0x18 + 4, 0x400)).split(b'\0')[0]
        return '%s:%s' % (TYPE_NAMES[vtype], text.decode('latin1'))
    if vtype == VAR_VECTOR:
        return 'vector:%08x,%08x,%08x' % struct.unpack('<3I', m.uc.mem_read(u, 12))
    if vtype == VAR_UNDEFINED:
        return 'undefined'                      # its u is stale stack memory (Scr_AddUndefined writes the type)
    if vtype == 1:
        return fmt_object(m, u)
    return '%s:%08x' % (TYPE_NAMES.get(vtype, 'type%d' % vtype), u)


def fmt_object(m, id):
    """An object result: an array as array:[key=value;...] in sibling order (first child to last), else its type."""
    objects = m.u32(VARGLOB)
    kind = m.u32(objects + id * 8 + 4) & 0x7f
    if kind != 0x15:
        return 'object%d' % kind
    children, values = m.u32(VARGLOB + 0x80), m.u32(VARGLOB + 0x180)
    parts = []
    index = m.u32(children + id * 8)
    while index:
        rec = values + index * 0x1c
        u, vtype = m.u32(rec), bytes(m.uc.mem_read(rec + 0xc, 1))[0]
        name = (struct.unpack('<H', m.uc.mem_read(rec + 0x10, 2))[0] << 8) | bytes(m.uc.mem_read(rec + 0xd, 1))[0]
        if name < 0x10000:
            key = 's' + bytes(m.uc.mem_read(base.NODES + name * 0x18 + 4, 0x400)).split(bytes(1))[0].decode('latin1')
        elif name < 0x18000:
            key = 'o%d' % (name - 0x10000)
        else:
            key = 'i%d' % (name - 0x800000)
        parts.append('%s=%s' % (key, fmt_value(m, vtype, u)))
        index = m.u32(rec + 0x14)
    return 'array:[%s]' % ';'.join(parts)


def fmt_arg(kind, v):
    if kind == 'u':
        return 'u'
    if kind == 'j':
        return 'j"%s"' % v
    if kind == 'a':
        return 'a[%s]' % ';'.join(('%s=' % key if key is not None else '') + fmt_arg(k, x) for key, k, x in v)
    if kind == 'f':
        return 'f%08x' % f32(v)
    if kind == 'i':
        return 'i%d' % v
    if kind == 's':
        return 's"%s"' % v
    return 'v(%08x,%08x,%08x)' % tuple(f32(c) for c in v)


class Oracle:
    def __init__(self):
        self.m = m = base.Machine()
        m.call(0x61a670)                        # SL_Init
        m.call(0x565f30)                        # GScr_LoadConsts: the C# test interns the same constants first
        # The variable pools (lane B's Scr_InitVariables 00515480, PMem_AllocNamed stood in by zeroed bump memory) and
        # gScrVarPub[0].bInited, so array builtins run on retail's own pools.
        self.pmem = PMEM_BASE
        m.uc.mem_map(PMEM_BASE, 0x01000000)
        m.uc.hook_add(UC_HOOK_CODE, self._pmem, begin=PMEM, end=PMEM)
        m.call(0x515480, (0,))
        m.uc.mem_write(VAR_PUB + 0x30, b'\1')
        m.uc.hook_add(UC_HOOK_CODE, self._error, begin=SCR_ERROR_INTERNAL, end=SCR_ERROR_INTERNAL)
        m.uc.hook_add(UC_HOOK_CODE, self._va, begin=VA, end=VA)
        m.uc.hook_add(UC_HOOK_CODE, self._com_sprintf, begin=COM_SPRINTF, end=COM_SPRINTF)
        # Sys_Milliseconds (005bd480): 0, as the C# test host answers (resettimeout stores it).
        m.uc.hook_add(UC_HOOK_CODE, self._return_zero, begin=SYS_MILLISECONDS, end=SYS_MILLISECONDS)
        # The Windows process defaults (x87 control word 0x27f: 53-bit precision, all exceptions masked; MXCSR 0x1f80).
        # Open item: the retail game's FPU precision after the D3D device is created (24-bit unless FPU_PRESERVE).
        m.uc.reg_write(UC_X86_REG_FPCW, 0x27f)
        m.uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)
        # The CRT's SSE2 dispatch flags as its startup sets them on any SSE2 machine (__sse2_available 043c7bc8:
        # _ftol2 -> cvttsd2si; __use_sse2_mathfcns 043c7bc0: pow / ceil / ... take their SSE2 bodies).
        self.w32(0x43c7bc8, 1)
        self.w32(0x43c7bc0, 1)
        self.vec_next = VECTORS

    def _pmem(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret, n = struct.unpack('<II', uc.mem_read(esp, 8))
        uc.reg_write(UC_X86_REG_EAX, self.pmem)
        self.pmem += (n + 0xfff) & ~0xfff
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def _error(self, uc, address, size, user):
        text = bytes(uc.mem_read(ERROR_MESSAGE, 0x400)).split(b'\0')[0].decode('latin1')
        self.error = text
        uc.emu_stop()

    def _return_zero(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        uc.reg_write(UC_X86_REG_EAX, 0)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, struct.unpack('<I', uc.mem_read(esp, 4))[0])

    def _com_sprintf(self, uc, address, size, user):
        # Com_sprintf (0041aa60): _vsnprintf(dest, size, fmt, args) (the CRT's, which needs the per-thread locale data
        # the oracle does not model), then dest[size - 1] = 0; formatted here like va. _vsnprintf writes at most size
        # bytes and returns -1 when the text does not fit.
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret, dest, n, fmt = struct.unpack('<IIII', uc.mem_read(esp, 16))
        text = printf_subset(t6mp_image.image_cstr(fmt).decode('latin1'), uc, esp + 16).encode('latin1')
        uc.mem_write(dest, (text + bytes(1))[:n])
        uc.mem_write(dest + n - 1, bytes(1))
        uc.reg_write(UC_X86_REG_EAX, len(text) if len(text) <= n else 0xffffffff)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def _va(self, uc, address, size, user):
        # va (00539660): the message formats the handlers use, formatted here (the thread-local va buffers need the
        # engine's TLS); see printf_subset.
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret, fmt = struct.unpack('<II', uc.mem_read(esp, 8))
        text = printf_subset(t6mp_image.image_cstr(fmt).decode('latin1'), uc, esp + 8)
        uc.mem_write(VA_BUFFER, text.encode('latin1') + bytes(1))
        uc.reg_write(UC_X86_REG_EAX, VA_BUFFER)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def w32(self, a, v):
        self.m.uc.mem_write(a, struct.pack('<I', v & 0xffffffff))

    def value(self, kind, v):
        m = self.m
        if kind == 'u':
            return 0, 0
        if kind == 'j':
            m.uc.mem_write(base.SCRATCH, v.encode('latin1') + bytes(1))
            return 3, m.call(0x5e8b20, (base.SCRATCH, 0, 0xe)) & 0xffff      # VAR_ISTRING
        if kind == 'a':
            return self.array(v)
        if kind == 'f':
            return VAR_FLOAT, f32(v)
        if kind == 'i':
            return VAR_INTEGER, v & 0xffffffff
        if kind == 's':
            m.uc.mem_write(base.SCRATCH, v.encode('latin1') + bytes(1))
            return VAR_STRING, m.call(0x5e8b20, (base.SCRATCH, 0, 0xe)) & 0xffff
        a = self.vec_next + 4
        self.vec_next += 0x20
        self.w32(a - 4, 1000)                   # a refcount no release reaches
        m.uc.mem_write(a, struct.pack('<3f', *v))
        return VAR_VECTOR, a

    def array(self, elements):
        """An array parameter built by t6mp's own pushes on an empty VM stack: Scr_MakeArray (0049e5e0), then per element
        Scr_AddValue (004783b0) and Scr_AddArray (00502320) or Scr_AddArrayStringIndexed (006b3090); the pointer left on
        top (its one reference) becomes the parameter."""
        m = self.m
        stack = VM_PUB + STACK
        self.w32(VM_PUB + MAXSTACK, stack + 2047 * 8)
        self.w32(VM_PUB + TOP, stack)
        self.w32(VM_PUB + OUTPARAM, 0)
        self.w32(VM_PUB + INPARAM, 0)
        m.call(0x49e5e0, (0,))
        for key, k, x in elements:
            vtype, u = self.value(k, x)
            m.uc.mem_write(VALUE_SCRATCH, struct.pack('<iI', vtype, u))
            m.call(0x4783b0, (0, VALUE_SCRATCH))
            if key is None:
                m.call(0x502320, (0,))
            else:
                m.uc.mem_write(base.SCRATCH, key.encode('latin1') + bytes(1))
                m.call(0x6b3090, (0, m.call(0x5e8b20, (base.SCRATCH, 0, 0xe)) & 0xffff))
        top = m.u32(VM_PUB + TOP)
        result = m.u32(top), m.u32(top + 4)
        self.w32(VM_PUB + TOP, stack)
        self.w32(VM_PUB + INPARAM, 0)
        # One more reference (never released), so the array outlives the handler's clearing of its parameters and its
        # state after the call can be printed.
        refcount = m.u32(VARGLOB) + result[1] * 8
        m.uc.mem_write(refcount, struct.pack('<H', struct.unpack('<H', m.uc.mem_read(refcount, 2))[0] + 1))
        return result

    def load_tables(self, path):
        """Places the tables of path (T6ContentTests gsc-builtins --dump-tables: this install's tables as the port's
        zone loader reads them) in memory as StringTable structs (name, columnCount, rowCount, values, cellIndex; cells
        of {string, hash}) and hooks StringTable_GetAsset_FastFile to hand them out by name (case-insensitive: the
        cache and DB_FindXAssetHeader both compare so). A name the dump lacks stops the run."""
        m = self.m
        m.uc.mem_map(TABLES, TABLES_SIZE)
        self.table_next = TABLES
        self.tables = {}
        for name, table in json.load(open(path, encoding='utf-8')).items():
            self.tables[name.lower()] = self._place_table(name, table)
        m.uc.hook_add(UC_HOOK_CODE, self._get_asset, begin=STRINGTABLE_GET_ASSET, end=STRINGTABLE_GET_ASSET)

    def _alloc(self, data):
        a = self.table_next
        self.m.uc.mem_write(a, data)
        self.table_next = (a + len(data) + 3) & ~3
        return a

    def _place_table(self, name, table):
        name_address = self._alloc(name.encode('latin1') + bytes(1))
        cells = b''
        for text, hash_ in table['cells']:
            string = 0 if text is None else self._alloc(text.encode('latin1') + bytes(1))
            cells += struct.pack('<Ii', string, hash_)
        values = self._alloc(cells) if cells else 0
        index = self._alloc(struct.pack('<%dh' % len(table['cellIndex']), *table['cellIndex'])) if table['cellIndex'] else 0
        return self._alloc(struct.pack('<IiiII', name_address, table['columns'], table['rows'], values, index))

    def _get_asset(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret, name, out = struct.unpack('<III', uc.mem_read(esp, 12))
        text = bytes(uc.mem_read(name, 0x100)).split(bytes(1))[0].decode('latin1')
        header = self.tables.get(text.lower())
        if header is None:
            raise RuntimeError('string table %s is not in the --tables dump' % text)
        uc.mem_write(out, struct.pack('<I', header))
        uc.reg_write(UC_X86_REG_EAX, header)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        uc.reg_write(UC_X86_REG_EIP, ret)

    def dvar_state(self, name):
        """The dvar named name after the case: Dvar_FindVar (0042d410); none, or flags (+0xc), type (+0x10) and
        Dvar_GetVariantString (00553ea0)."""
        m = self.m
        m.uc.mem_write(base.SCRATCH, name.encode('latin1') + bytes(1))
        dvar = m.call(0x42d410, (base.SCRATCH,))
        if dvar == 0:
            return 'none'
        text = bytes(m.uc.mem_read(m.call(0x553ea0, (dvar,)), 0x400)).split(bytes(1))[0].decode('latin1')
        return 'flags=%x,type=%d,value=%s' % (m.u32(dvar + 0xc), m.u32(dvar + 0x10), text)

    def run(self, handler, args):
        m = self.m
        stack = VM_PUB + STACK
        self.w32(VM_PUB + MAXSTACK, stack + 2047 * 8)
        # The parameter vectors of earlier cases are dead (only this case's parameters are read): reuse the region.
        self.vec_next = VECTORS
        values = [self.value(k, v) for k, v in args]
        # parameter 0 on top: push the last parameter first
        top = stack
        for vtype, u in reversed(values):
            top += 8
            self.w32(top, vtype)
            self.w32(top + 4, u)
        self.w32(VM_PUB + TOP, top)
        self.w32(VM_PUB + OUTPARAM, len(values))
        self.w32(VM_PUB + INPARAM, 0)
        self.error = None
        # Each case starts with no pending error: gScrVarPub[0].error_message (02e1a508) NULL, error_index (+0xc) 0
        # (Scr_SetErrorMessage keeps the first message while one is set).
        self.w32(VAR_PUB + 8, 0)
        self.w32(VAR_PUB + 0xc, 0)
        m.call(handler)
        if self.error is not None:
            result = 'error:%s' % self.error
        elif m.u32(VM_PUB + INPARAM) != 1:
            result = 'none'
        else:
            top = m.u32(VM_PUB + TOP)
            result = fmt_value(m, m.u32(top), m.u32(top + 4))
        # The array parameters as the handler left them (the in-place builtins push nothing).
        arrays = [u for (k, _), (_, u) in zip(args, values) if k == 'a']
        if arrays:
            result += ' after:' + ','.join(fmt_object(m, u) for u in arrays)
        # Back to the empty stack as the C# test does (the parameters still out: Scr_ClearOutParams 00403360; whatever
        # the handler pushed: RemoveRefToValue 006edb20), so the memory tree does not fill up over the cases.
        if self.error is None:
            if m.u32(VM_PUB + OUTPARAM) != 0:
                m.call(0x403360, (0,))
            while m.u32(VM_PUB + TOP) > stack:
                top = m.u32(VM_PUB + TOP)
                m.call(0x6edb20, (0, m.u32(top), m.u32(top + 4)))
                self.w32(VM_PUB + TOP, top - 8)
        return result


def handlers():
    """name -> t6mp handler, from the generated table (common_functions then functions)."""
    path = os.path.join(HERE, '..', 'Source', 'T6Content', 'Gsc', 'GscBuiltins.g.cs')
    import re
    out = {}
    for m in re.finditer(r'new\("([^"]+)", 0x[0-9a-f]+, -?\d+, -?\d+, 0x([0-9a-f]+), \d\)', open(path).read()):
        out.setdefault(m.group(1), int(m.group(2), 16))
    return out


def cs_literal(s):
    return '"' + ''.join(ch if 32 <= ord(ch) < 127 and ch not in '"\\' else '\\x%04x' % ord(ch) for ch in s) + '"'


def arg_token(kind, v):
    """The C# test's argument encoding: f<bits hex>, i<int>, s<text>, v<bits>,<bits>,<bits>, a<element>|<element>...
    (an array built in order; an element is a token, or @<key>=<token> for a string key)."""
    if kind == 'u':
        return 'u'
    if kind == 'j':
        return 'j' + v
    if kind == 'a':
        return 'a' + '|'.join(('@%s=' % key if key is not None else '') + arg_token(k, x) for key, k, x in v)
    if kind == 'f':
        return 'f%08x' % f32(v)
    if kind == 'i':
        return 'i%d' % v
    if kind == 's':
        return 's' + v
    return 'v%08x,%08x,%08x' % tuple(f32(c) for c in v)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    ap.add_argument('--list', action='store_true')
    ap.add_argument('--emit-cs', default=None, help='write the cases and t6mp\'s results as a C# table')
    ap.add_argument('--tables', required=True,
                    help='the string tables of T6ContentTests gsc-builtins <install> --dump-tables=<path>')
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    table = handlers()
    oracle = Oracle()
    oracle.load_tables(a.tables)
    lines, rows = [], []
    for case in cases():
        name, args = case[0], case[1]
        state = case[2] if len(case) > 2 else (0, 0)
        # The engine state the session builtins read: sSessionModeState (02562ac4), sGameModeState (02560890).
        oracle.w32(SESSION_MODE_STATE, state[0])
        oracle.w32(GAME_MODE_STATE, state[1])
        result = oracle.run(table[name], args)
        if name in DVAR_BUILTINS:
            result += ' dvar:' + oracle.dvar_state(args[0][1])
        state_token = 'session=%d;gamemode=%d' % state if state != (0, 0) else ''
        lines.append('%s(%s)%s -> %s' % (name, ', '.join(fmt_arg(k, v) for k, v in args),
                                         ' [%s]' % state_token if state_token else '', result))
        rows.append((name, [arg_token(k, v) for k, v in args], state_token, result))
    if a.list:
        print('\n'.join(lines))
    digest = hashlib.sha1('\n'.join(lines).encode()).hexdigest()
    print('builtins %d cases sha1 %s' % (len(lines), digest))
    if a.emit_cs:
        out = ['// <auto-generated>',
               '// Tools/gsc_builtins_oracle.py --emit-cs: t6mp\'s own builtin handlers on these parameters (unicorn). Do not',
               '// edit; regenerate.',
               '// </auto-generated>',
               'internal static class GscBuiltinsOracle',
               '{',
               '    public const string Sha1 = "%s";' % digest,
               '',
               '    public static readonly (string Name, string[] Args, string State, string Result)[] Cases =',
               '    [']
        for name, args, state_token, result in rows:
            out.append('        (%s, [%s], %s, %s),' % (cs_literal(name), ', '.join(cs_literal(x) for x in args),
                                                  cs_literal(state_token), cs_literal(result)))
        out += ['    ];', '}']
        open(a.emit_cs, 'w', encoding='utf-8', newline='\n').write('\n'.join(out) + '\n')


if __name__ == '__main__':
    main()
