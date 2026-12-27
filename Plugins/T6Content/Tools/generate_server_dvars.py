#!/usr/bin/env python3
"""
Generates Source/T6Content/LuiCod/Dvars.ServerGame.g.cs: the server game's dvar registrations that G_InitGame makes
(t6mp 006a21a0 calls BG_RegisterServerDvars when its registerDvars argument is set; server G_InitGame 005a26c0).

Evidence (the same machinery and rules as Tools/generate_dvar_catalog.py):
  * t6mp's BG_RegisterServerDvars (006a5410) is a CEG-protected call (its body is encrypted), so its registrations come
    from the dedicated server's compile of the same function (server 0059d660, emulated by dvar_catalog.server_emu).
  * Its callees are taken from t6mp when t6mp has a plain body that registers the same first name (found by the code
    that pushes that name's string), else from the server compile. Callees the boot catalog (DvarCatalog.g.cs) already
    emits under the same name (BG_RegisterDvars, G_RegisterConnectPaths) are called, not re-emitted.

Usage: python Tools/generate_server_dvars.py [--t6mp PATH] [--server PATH] [--map PATH] [--cache DIR] [--out FILE]
"""
import argparse
import bisect
import os
import re
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import boot, server_emu, t6mp_image, t6mp_static  # noqa: E402
import generate_dvar_catalog as cat  # noqa: E402

PLUGIN = os.path.dirname(HERE)
ROOT = 'BG_RegisterServerDvars'


def catalog_methods(path):
    text = open(path, encoding='utf-8').read()
    return set(re.findall(r'^    internal void (\w+)\(\)', text, re.M))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe'))
    ap.add_argument('--server', default=r'E:\GitHub\BlackOps2\Retail\CoDMPServer_s_PC.exe')
    ap.add_argument('--map', default=r'E:\GitHub\BlackOps2\Retail\CoDMPServer_s_PC.map')
    ap.add_argument('--cache', default=os.path.join(os.environ.get('TEMP', '/tmp'), 't6_dvar_catalog'))
    ap.add_argument('--out', default=os.path.join(PLUGIN, 'Source', 'T6Content', 'LuiCod', 'Dvars.ServerGame.g.cs'))
    a = ap.parse_args()
    os.makedirs(a.cache, exist_ok=True)
    t6mp_image.load(a.t6mp)
    t6mp_static.load(a.cache)
    starts = t6mp_static.starts
    existing = catalog_methods(os.path.join(PLUGIN, 'Source', 'T6Content', 'LuiCod', 'DvarCatalog.g.cs'))
    server = server_emu.ServerImage(a.server, a.map)

    def t6mp_function_registering(name):
        i = t6mp_image.IMG.find(name + b'\0')
        if i < 0:
            return None
        pat = b'\x68' + struct.pack('<I', t6mp_image.BASE + i)
        o = t6mp_image.IMG.find(pat)
        if o < 0 or t6mp_image.BASE + o >= t6mp_static.TEXT_END:
            return None
        return starts[bisect.bisect_right(starts, t6mp_image.BASE + o) - 1]

    em = cat.Emitter()
    methods = []      # (name, where, source, lines)
    notes = []
    root_lines = []
    count = 0
    for e in server.emulate(ROOT):
        if e[0] == 'REG':
            root_lines.append('        ' + em.registration(('REG',) + e[1:] + ((),), server_origin=True))
            count += 1
            continue
        if e[0] != 'EXT':
            continue
        callee = e[1]
        if callee in existing:
            root_lines.append('        %s();   // DvarCatalog.g.cs' % callee)
            continue
        sub = [x for x in server.emulate(callee) if x[0] == 'REG']
        if not sub:
            notes.append('%s registers nothing' % callee)
            continue
        t = t6mp_function_registering(sub[0][1])
        lines = []
        source = 'the server compile (no plain t6mp body registers its first name)'
        if t is not None:
            ev = boot.emulate_function(a.t6mp, a.cache, t)
            funcs, _ = cat.build_tree([('ROOT', t)] + ev)
            regs = [it for it in funcs[t].items if it[0] == 'reg']
            if regs:
                if [it[1][1] for it in regs] != [x[1] for x in sub]:
                    notes.append('%s: t6mp %08x registers %d names, server %d; t6mp used' % (callee, t, len(regs), len(sub)))
                for it in funcs[t].items:
                    if it[0] == 'reg':
                        lines.append('        ' + em.registration(it[1]))
                        count += 1
                    elif it[0] == 'op':
                        lines.append('        ' + em.dvarop(it[1]))
                source = 't6mp'
            else:
                t = None
                notes.append('%s: the t6mp body registered nothing on its own; server registrations used' % callee)
        if not lines:
            for x in sub:
                lines.append('        ' + em.registration(('REG',) + x[1:] + ((),), server_origin=True))
                count += 1
        where = ('t6mp %08x, ' % t if t is not None else '') + 'server %08x' % server.fn[callee]
        methods.append((callee, where, source, lines))
        root_lines.append('        %s();' % callee)

    body = ['', '    // ' + '-' * 113,
            '    // t6mp 006a5410 (CEG-protected), server %08x: %s. Registrations from the server compile.' % (server.fn[ROOT], ROOT),
            '    // ' + '-' * 113,
            '    internal void %s()' % ROOT, '    {'] + root_lines + ['    }']
    for name, where, source, lines in methods:
        body += ['', '    // ' + '-' * 113, '    // %s: %s. Registrations from %s.' % (where, name, source),
                 '    // ' + '-' * 113, '    internal void %s()' % name, '    {'] + lines + ['    }']
    enum_lines = ['    static readonly byte[][] %s = [%s];' % (field.replace('s_enum_', 's_senum_'),
                                                                ', '.join(cat.u8lit(s) + '.ToArray()' for s in strings))
                  for strings, field in em.enum_fields.items()]
    text = '\n'.join(body)
    for strings, field in em.enum_fields.items():
        text = text.replace(field + ',', field.replace('s_enum_', 's_senum_') + ',')
    head = [
        '// <auto-generated>',
        '// Generated by Tools/generate_server_dvars.py from the dedicated server image (BG_RegisterServerDvars is',
        '// CEG-encrypted in t6mp) and t6mp\'s plain callee bodies. Do not edit; regenerate.',
        '// </auto-generated>',
        'namespace T6.Content.LuiCod;',
        '',
        '// The server game\'s dvars: G_InitGame (t6mp 006a21a0) registers them through BG_RegisterServerDvars when its',
        '// registerDvars argument is set (the server game port, BlackOps2CSharp T6.Game, calls this).',
        'internal sealed partial class Dvars',
        '{',
    ]
    open(a.out, 'w', encoding='utf-8', newline='\n').write('\n'.join(head + enum_lines) + text + '\n}\n')
    print('%s: %d registrations, %d callee methods' % (a.out, count, len(methods)))
    for n in notes:
        print('  note: ' + n)


if __name__ == '__main__':
    main()
