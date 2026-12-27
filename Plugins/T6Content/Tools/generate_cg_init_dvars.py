#!/usr/bin/env python3
"""
Generates Source/T6Content/LuiCod/DvarCatalog.CgInit.g.cs: the dvar registrations of the retail client's CG_Init
(t6mp 00506980), which the boot catalog (DvarCatalog.g.cs: WinMain / Com_Init) never reaches.

Evidence: t6mp.exe. CG_Init's call graph is walked statically to depth 2 for the functions that register dvars
directly (dvar_catalog.t6mp_static.direct); each one is emulated on its own (dvar_catalog.boot.emulate_function) and
every Dvar_RegisterVariant call is recorded with the exact value / domain words, as generate_dvar_catalog.py does for
the boot. A function the boot catalog already holds (the boot reaches it from another caller) is called by its
catalog name: retail registers those dvars again in CG_Init, which changes nothing. A function that sets dvars or
calls out without registering anything is listed in the report and not emitted.

Usage: python Tools/generate_cg_init_dvars.py [--t6mp PATH] [--cache DIR] [--out FILE]
"""
import argparse
import bisect
import os
import re
import sys

import capstone

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import boot, t6mp_image, t6mp_static  # noqa: E402
import generate_dvar_catalog as G  # noqa: E402

PLUGIN = os.path.dirname(HERE)
CG_INIT = 0x506980

# Retail names of the registrars the boot catalog does not hold (the dedicated server's symbols for the same bodies).
NAMES = {
    0x5b95a0: 'CG_RegisterHudDvars_desc',        # hud_enable, hud_fade_*, hud_health*: no server symbol (cgame only)
    0x6d9890: 'CG_RegisterGameMessageDvars_desc',  # con_gameMsgWindow%d*: the cgame's registration of the four windows
    0x5533f0: 'FX_RegisterDvars',
    0x4e04a0: 'AimAssist_RegisterDvars',
    0x793d80: 'AimTarget_RegisterDvars',
}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe'))
    ap.add_argument('--cache', default=os.path.join(os.environ.get('TEMP', '/tmp'), 't6_dvar_catalog'))
    ap.add_argument('--out', default=os.path.join(PLUGIN, 'Source', 'T6Content', 'LuiCod', 'DvarCatalog.CgInit.g.cs'))
    ap.add_argument('--catalog', default=os.path.join(PLUGIN, 'Source', 'T6Content', 'LuiCod', 'DvarCatalog.g.cs'))
    a = ap.parse_args()
    os.makedirs(a.cache, exist_ok=True)
    t6mp_image.load(a.t6mp)
    t6mp_static.load(a.cache)
    starts = t6mp_static.starts
    starts_set = set(starts)
    md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)

    def calls(f):
        end = starts[bisect.bisect_right(starts, f)]
        code = bytes(t6mp_image.IMG[f - t6mp_image.BASE:end - t6mp_image.BASE])
        # A call, or a tail jump into another function (AimTarget_Init 005e9c70 ends in `jmp AimTarget_RegisterDvars`).
        return [(i.address, int(i.op_str, 16)) for i in md.disasm(code, f)
                if i.op_str.startswith('0x') and (i.mnemonic == 'call' or
                    i.mnemonic == 'jmp' and not f <= int(i.op_str, 16) < end and int(i.op_str, 16) in starts_set)]

    found = []      # (function, call path) in CG_Init's call order
    seen = set()

    def walk(f, depth, path):
        for site, t in calls(f):
            if not 0x401000 <= t < t6mp_static.TEXT_END:
                continue
            if t in t6mp_static.direct:
                if all(x[0] != t for x in found):
                    found.append((t, path + [site]))
            elif depth < 2 and t not in seen:
                seen.add(t)
                walk(t, depth + 1, path + [site])
    walk(CG_INIT, 0, [])

    catalog = open(a.catalog, encoding='utf-8').read()
    held = {int(m.group(1), 16): m.group(2) for m in re.finditer(r'// t6mp ([0-9a-f]{8})(?:, server [0-9a-f]{8})?: (\w+)\.', catalog)}

    em = G.Emitter()
    methods = []
    order = []
    report = []
    for t, path in found:
        via = ' > '.join('%08x' % p for p in path)
        if t in held:
            order.append('        %s();   // %s -> t6mp %08x (the boot catalog holds it)' % (held[t], via, t))
            continue
        events = boot.emulate_function(a.t6mp, a.cache, t)
        regs = [e for e in events if e[0] in ('REG', 'INLINEREG')]
        if not regs:
            report.append('%08x (via %s): registers nothing on its own (%s)' % (t, via, ', '.join(sorted({e[0] for e in events})) or 'no events'))
            continue
        if any(e[0] == 'FAULT' for e in events):
            raise SystemExit('%08x: the emulated body faulted after %d registrations; it needs a hand transcription' % (t, len(regs)))
        name = NAMES.get(t) or 'Sub_%08x_desc' % t
        lines = ['    // t6mp %08x: %s (CG_Init %s). %d registrations.' % (t, name, via, len(regs)),
                 '    internal void %s()' % name, '    {']
        lines += ['        ' + em.registration(e) for e in regs]
        lines.append('    }')
        methods.append('\n'.join(lines))
        order.append('        %s();   // %s -> t6mp %08x' % (name, via, t))

    out = ['// <auto-generated>',
           '// Generated by Tools/generate_cg_init_dvars.py from the retail client image (t6mp.exe). Do not edit; regenerate.',
           '// </auto-generated>',
           'namespace T6.Content.LuiCod;',
           '',
           '// The dvar registrations of the retail client\'s CG_Init (t6mp 00506980), in its call order. The boot catalog',
           '// (DvarCatalog.g.cs) holds what WinMain / Com_Init register; these are registered when the cgame initialises.',
           'internal sealed partial class Dvars',
           '{']
    for key, field in em.enum_fields.items():
        out.append('    static readonly byte[][] %s_cginit = [%s];' % (field, ', '.join('%s.ToArray()' % G.u8lit(s) for s in key)))
    out.append('    /// <summary>Every dvar registrar CG_Init (t6mp 00506980) reaches, in its call order.</summary>')
    out.append('    internal void CG_Init_RegisterDvars()')
    out.append('    {')
    out += order
    out.append('    }')
    for m in methods:
        out.append('')
        out.append(m)
    out.append('}')
    text = '\n'.join(out) + '\n'
    for key, field in em.enum_fields.items():
        text = text.replace(field + ',', field + '_cginit,')
    open(a.out, 'w', encoding='utf-8', newline='\n').write(text)
    print('wrote %s: %d registrars called, %d emitted' % (a.out, len(order), len(methods)))
    for r in report:
        print('  not emitted:', r)


if __name__ == '__main__':
    main()
