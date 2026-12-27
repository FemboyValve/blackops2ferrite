#!/usr/bin/env python3
"""
Generates Source/T6Content/Gsc/GscConsts.g.cs: the script-string constants GScr_LoadConsts (t6mp 00565f30) interns at
boot, in retail order, with the scr_const_t member each lands in.

Evidence: t6mp.exe (--t6mp): GScr_LoadConsts is a run of `push <string>; call 00479b40; mov word ptr
[scr_const + offset], ax` steps (00479b40 -> 00501a60: SL_GetStringOfSize(str, 1, strlen + 1, 6)), interleaved by the
compiler and ending with a tail jump; every step is read from the code and any other instruction stops the generator.
The member a step stores into is its t6mp offset (scr_const at 024e5588, one ushort per member): t6mp's scr_const_t
has 728 members, the dedicated server's 720 (the BlackOps2 reference, PDB-exact). Member names come from the
reference's GScr_LoadConsts (--reference, Game/Shared/Modules/scr_const.obj_*/source.cpp), aligned with t6mp's
sequence by the interned text: every reference step matches a t6mp step in order, and t6mp adds the eight
tag_flash_gunner* steps, which keep their text as a descriptive member name.

Usage: python Tools/generate_gsc_consts.py [--t6mp PATH] [--reference FILE] [--out FILE]
"""
import argparse
import difflib
import glob
import os
import re
import sys

import capstone

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402

LOAD_CONSTS = 0x565f30
SL_GET_CONST = 0x479b40      # SL_GetString(str, 1) -> 00501a60 -> SL_GetStringOfSize(str, 1, len, 6)
SCR_CONST = 0x24e5588


def reference_steps(path):
    """(member, text) per `scr_const.<member> = ` of the reference's GScr_LoadConsts, with the text of the string call
    before it."""
    steps, last = [], None
    for line in open(path, encoding='latin1').read().splitlines():
        m = re.search(r'\("((?:[^"\\]|\\.)*)"', line)
        if m and 'SL_' in line:
            last = m.group(1)
        m = re.search(r'scr_const\.(\w+) = ', line)
        if m:
            steps.append((m.group(1), last))
    return steps


def t6mp_steps():
    image, base = t6mp_image.IMG, t6mp_image.BASE
    md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
    md.detail = True
    # MSVC interleaves the steps: `push s1; call; push s2; mov [c1], ax; call; ...`: the string pushed last belongs to
    # the next call, and a store takes the result of the call before it.
    steps, pushed, result_of, tail = [], None, None, None
    for ins in md.disasm(image[LOAD_CONSTS - base:LOAD_CONSTS - base + 0x4000], LOAD_CONSTS):
        ops = ins.operands
        if ins.mnemonic == 'jmp' and ops[0].type == capstone.x86.X86_OP_IMM:
            tail = ops[0].imm
            break
        if ins.mnemonic == 'push' and ops[0].type == capstone.x86.X86_OP_IMM:
            if pushed is not None:
                raise SystemExit('%08x: a second push before the call' % ins.address)
            pushed = ops[0].imm & 0xffffffff
        elif ins.mnemonic == 'call' and ops[0].type == capstone.x86.X86_OP_IMM and ops[0].imm == SL_GET_CONST:
            if pushed is None or result_of is not None:
                raise SystemExit('%08x: call without its string, or a result not stored' % ins.address)
            result_of, pushed = pushed, None
        elif (ins.mnemonic == 'mov' and ops[0].type == capstone.x86.X86_OP_MEM and ops[0].size == 2
              and ops[1].type == capstone.x86.X86_OP_REG and ins.reg_name(ops[1].reg) == 'ax'):
            if result_of is None:
                raise SystemExit('%08x: store without a call' % ins.address)
            offset = (ops[0].mem.disp & 0xffffffff) - SCR_CONST
            s = t6mp_image.image_cstr(result_of)
            if s is None or offset < 0 or offset % 2:
                raise SystemExit('%08x: bad const (string %08x, offset %d)' % (ins.address, result_of, offset))
            steps.append((offset // 2, s))
            result_of = None
        elif ins.mnemonic == 'add' and ins.op_str.startswith('esp, 0x'):
            continue   # the batched stack cleanups
        else:
            raise SystemExit('%08x: unexpected %s %s in GScr_LoadConsts' % (ins.address, ins.mnemonic, ins.op_str))
    if pushed is not None or result_of is not None or tail is None:
        raise SystemExit('GScr_LoadConsts ended inside a step, or without its tail jump')
    return steps, tail


def cs_string(b):
    return '"' + ''.join(chr(c) if 32 <= c < 127 and c not in (34, 92) else '\\x%02x' % c for c in b) + '"'


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    ap.add_argument('--reference', default=None)
    ap.add_argument('--out', default=os.path.join(HERE, '..', 'Source', 'T6Content', 'Gsc', 'GscConsts.g.cs'))
    a = ap.parse_args()
    reference = a.reference or glob.glob(r'E:\GitHub\BlackOps2\Game\Shared\Modules\scr_const.obj_*\source.cpp')[0]
    t6mp_image.load(a.t6mp)
    ref = reference_steps(reference)
    t6, tail = t6mp_steps()

    names = {}
    matcher = difflib.SequenceMatcher(a=[t for _, t in ref], b=[t.decode('latin1') for _, t in t6], autojunk=False)
    for tag, i1, i2, j1, j2 in matcher.get_opcodes():
        if tag == 'equal':
            for k in range(i2 - i1):
                member, _ = ref[i1 + k]
                index = t6[j1 + k][0]
                if names.setdefault(index, member) != member:
                    raise SystemExit('member %d named both %s and %s' % (index, names[index], member))
        elif tag == 'insert':
            for j in range(j1, j2):
                index, text = t6[j]
                names.setdefault(index, re.sub(r'\W', '_', text.decode('latin1')))
        else:
            raise SystemExit('reference steps %d..%d (%s) have no t6mp counterpart' % (i1, i2, tag))
    count = max(i for i, _ in t6) + 1
    missing = [i for i in range(count) if i not in names]

    out = ['// <auto-generated>',
           '// Tools/generate_gsc_consts.py from t6mp.exe (GScr_LoadConsts 00565f30, retail order) and the BlackOps2 reference',
           '// (member names). Do not edit; regenerate.',
           '// </auto-generated>',
           'namespace T6.Content.Gsc;',
           '',
           'internal static partial class GscConsts',
           '{',
           '    /// <summary>t6mp scr_const_t members (scr_const 024e5588, one ushort each).</summary>',
           '    public const int Count = %d;' % count,
           '',
           '    /// <summary>The function GScr_LoadConsts tail-calls after its last step (not part of the table).</summary>',
           '    public const uint TailCall = 0x%08x;' % tail,
           '',
           '    /// <summary>The steps of GScr_LoadConsts in retail order: (member index, member name, text). A member can',
           '    /// be written twice (the second SL_GetString returns the same string).</summary>',
           '    public static readonly (int Member, string Name, string Text)[] LoadOrder =',
           '    [']
    for index, text in t6:
        out.append('        (%d, "%s", %s),' % (index, names[index], cs_string(text)))
    out += ['    ];', '']
    out.append('    /// <summary>Members GScr_LoadConsts never writes (they keep 0).</summary>')
    out.append('    public static readonly int[] Unwritten = [%s];' % ', '.join(str(i) for i in missing))
    out.append('}')
    os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
    open(a.out, 'w', encoding='utf-8', newline='\n').write('\n'.join(out) + '\n')
    print('%d steps, %d members (%d never written) -> %s' % (len(t6), count, len(missing), os.path.abspath(a.out)))


if __name__ == '__main__':
    main()
