#!/usr/bin/env python3
"""
Generates Source/T6Content/Gsc/GscLinkData.g.cs: the static data of the retail client's GSC linker (cscr_obj_compiler).

Evidence: t6mp.exe (--t6mp), every address read from the code that uses it:
  * Scr_ResetObjCompile (t6mp 0053c7f0, server 00770ea0) seeds the canonical string table from gConstStrList: the
    loop reads `mov ebx, [ebp*4 + gConstStrList]` while `ebp < [gConstStrListCount]`, stores
    `[esi*4 + gCanonicalStringTable]` with `[gCanonicalStringTableCount]` as the index, bounded by `cmp esi, limit`
    ("Exceeded canonical string table limits"); its tail writes the stub builtins' handler addresses:
    `mov dword ptr [gServerStubFunction + 0xc], Scr_ServerStubFunctionUseError` / `[gClientStubFunction + 0xc],
    Scr_ClientStubFunctionUseError` (instance 1 takes the client one).
  * Scr_GetFunctionHandle (t6mp 00617550, server 00772380) answers a missing export with the code position
    `[gServerScriptStubFunction]` (instance 0) / `[gClientScriptStubFunction]` (instance 1): pointers to +4 of the stub
    globals. Each stub global is 0x14 bytes (the dedicated server's .map: gServerStubFunction 00bc1b94,
    gClientStubFunction 00bc1ba8, gServerScriptStubFunction 00bc1bbc; t6mp has the same spacing, 00d6fc44 / 00d6fc58).
    The generator emits the 20 bytes of each as t6mp's image holds them (the handler slot is 0 until
    Scr_ResetObjCompile writes it).

Usage: python Tools/generate_gsc_link_data.py [--t6mp PATH] [--out FILE]
"""
import argparse
import os
import struct
import sys

import capstone

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402

RESET_OBJ_COMPILE = 0x53c7f0
GET_FUNCTION_HANDLE = 0x617550
GET_FUNCTION_HANDLE_END = 0x617680   # the next function (t6mp 00617680) follows without padding
STUB_SIZE = 0x14


def disasm(fn, limit=0x200):
    md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
    md.detail = True
    img, base = t6mp_image.IMG, t6mp_image.BASE
    out = []
    for ins in md.disasm(img[fn - base:fn - base + limit], fn):
        out.append(ins)
        if ins.mnemonic == 'int3':
            break
    return out


def u32(a):
    return struct.unpack_from('<I', t6mp_image.IMG, a - t6mp_image.BASE)[0]


def mem_ops(ins):
    return [op for op in ins.operands if op.type == capstone.x86.X86_OP_MEM]


def reset_obj_compile():
    """(gConstStrList, gConstStrListCount, gCanonicalStringTable, gCanonicalStringTableCount, limit,
    [(slot, handler)] of the two stub handler stores) read from Scr_ResetObjCompile."""
    const_list = const_count = table = table_count = limit = None
    stores = []
    for ins in disasm(RESET_OBJ_COMPILE):
        mems = mem_ops(ins)
        if ins.mnemonic == 'mov' and mems and mems[0].mem.scale == 4 and ins.operands[0].type == capstone.x86.X86_OP_REG:
            const_list = const_list or mems[0].mem.disp
        elif ins.mnemonic == 'cmp' and mems and mems[0].mem.base == 0 and mems[0].mem.index == 0 and const_list and not const_count:
            const_count = mems[0].mem.disp
        elif ins.mnemonic == 'mov' and mems and mems[0].mem.scale == 4 and ins.operands[0].type == capstone.x86.X86_OP_MEM:
            table = mems[0].mem.disp
        elif ins.mnemonic == 'mov' and mems and ins.operands[0].type == capstone.x86.X86_OP_MEM \
                and mems[0].mem.base == 0 and mems[0].mem.index == 0 and ins.operands[1].type == capstone.x86.X86_OP_REG \
                and ins.operands[1].reg == capstone.x86.X86_REG_ESI:
            table_count = mems[0].mem.disp
        elif ins.mnemonic == 'cmp' and ins.operands[1].type == capstone.x86.X86_OP_IMM and ins.operands[1].imm > 0x100:
            limit = ins.operands[1].imm
        elif ins.mnemonic == 'mov' and mems and ins.operands[0].type == capstone.x86.X86_OP_MEM \
                and ins.operands[1].type == capstone.x86.X86_OP_IMM and ins.operands[1].imm > 0x400000:
            stores.append((mems[0].mem.disp, ins.operands[1].imm))
    if None in (const_list, const_count, table, table_count, limit) or len(stores) != 2:
        raise SystemExit('Scr_ResetObjCompile: unexpected shape %r' % ((const_list, const_count, table, table_count, limit, stores),))
    return const_list, const_count, table, table_count, limit, stores


def script_stub_pointers():
    """The two code-position globals Scr_GetFunctionHandle reads for a missing export: [server, client]."""
    ptrs = []
    for ins in disasm(GET_FUNCTION_HANDLE):
        mems = mem_ops(ins)
        if ins.mnemonic == 'mov' and mems and mems[0].mem.base == 0 and mems[0].mem.index == 0 \
                and ins.operands[0].type == capstone.x86.X86_OP_REG and mems[0].mem.disp > 0xd00000 \
                and ins.address < GET_FUNCTION_HANDLE_END:
            ptrs.append(mems[0].mem.disp)
    if len(ptrs) != 2:
        raise SystemExit('Scr_GetFunctionHandle: expected two stub pointer reads, found %r' % ptrs)
    return ptrs


def cs_string(b):
    out = []
    for c in b:
        if c in (0x22, 0x5c):
            out.append('\\' + chr(c))
        elif 0x20 <= c < 0x7f:
            out.append(chr(c))
        else:
            out.append('\\x%02x' % c)
    return '"' + ''.join(out) + '"'


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    ap.add_argument('--out', default=os.path.join(HERE, '..', 'Source', 'T6Content', 'Gsc', 'GscLinkData.g.cs'))
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)

    const_list, const_count_addr, table, table_count, limit, stores = reset_obj_compile()
    count = u32(const_count_addr)
    strings = [t6mp_image.image_cstr(u32(const_list + 4 * i)) for i in range(count)]
    if any(s is None for s in strings):
        raise SystemExit('gConstStrList: an entry is not a string')
    ptr_server, ptr_client = script_stub_pointers()
    code_server, code_client = u32(ptr_server), u32(ptr_client)
    stub_server, stub_client = code_server - 4, code_client - 4
    # The handler stores: the one inside the server stub global, the one inside the client stub global.
    handler = {}
    for slot, value in stores:
        for name, stub in (('server', stub_server), ('client', stub_client)):
            if stub <= slot < stub + STUB_SIZE:
                handler[name] = (slot - stub, value)
    if set(handler) != {'server', 'client'}:
        raise SystemExit('stub handler stores %r do not land in the stubs %08x / %08x' % (stores, stub_server, stub_client))

    def stub_bytes(stub):
        return t6mp_image.IMG[stub - t6mp_image.BASE:stub - t6mp_image.BASE + STUB_SIZE]

    out = [
        '// <auto-generated>',
        '// Tools/generate_gsc_link_data.py from t6mp.exe: the GSC linker\'s static data (cscr_obj_compiler). Do not edit;',
        '// regenerate.',
        '// </auto-generated>',
        'namespace T6.Content.Gsc;',
        '',
        'internal static class GscLinkData',
        '{',
        '    /// <summary>gConstStrListCount (t6mp %08x).</summary>' % const_count_addr,
        '    public const int gConstStrListCount = %d;' % count,
        '',
        '    /// <summary>The bound Scr_ResetObjCompile / SL_GetCanonicalString check before a new canonical string',
        '    /// (t6mp gCanonicalStringTable %08x, gCanonicalStringTableCount %08x).</summary>' % (table, table_count),
        '    public const uint CanonicalStringTableLimit = 0x%x;' % limit,
        '',
        '    /// <summary>gServerStubFunction (t6mp %08x) / gClientStubFunction (t6mp %08x): 0x%x bytes each.</summary>'
        % (stub_server, stub_client, STUB_SIZE),
        '    public const int StubFunctionSize = 0x%x;' % STUB_SIZE,
        '',
        '    /// <summary>gServerScriptStubFunction / gClientScriptStubFunction: the code position inside each stub.</summary>',
        '    public const int StubCodeOffset = 0x%x;' % (code_server - stub_server),
        '',
        '    /// <summary>The builtin handler slot Scr_ResetObjCompile writes inside each stub.</summary>',
        '    public const int StubHandlerOffset = 0x%x;' % handler['server'][0],
        '',
        '    /// <summary>Scr_ServerStubFunctionUseError (t6mp, written by Scr_ResetObjCompile for instance 0).</summary>',
        '    public const uint Scr_ServerStubFunctionUseError = 0x%08x;' % handler['server'][1],
        '',
        '    /// <summary>Scr_ClientStubFunctionUseError (t6mp, written by Scr_ResetObjCompile for instance 1).</summary>',
        '    public const uint Scr_ClientStubFunctionUseError = 0x%08x;' % handler['client'][1],
        '',
        '    /// <summary>gServerStubFunction as the t6mp image holds it.</summary>',
        '    public static ReadOnlySpan<byte> gServerStubFunction => [%s];' % ', '.join('0x%02x' % b for b in stub_bytes(stub_server)),
        '',
        '    /// <summary>gClientStubFunction as the t6mp image holds it.</summary>',
        '    public static ReadOnlySpan<byte> gClientStubFunction => [%s];' % ', '.join('0x%02x' % b for b in stub_bytes(stub_client)),
        '',
        '    /// <summary>gConstStrList (t6mp %08x): the canonical strings Scr_ResetObjCompile seeds, in order.</summary>' % const_list,
        '    public static readonly string[] gConstStrList =',
        '    [',
    ]
    for s in strings:
        out.append('        %s,' % cs_string(s))
    out += ['    ];', '}', '']
    with open(a.out, 'w', encoding='utf-8', newline='\n') as f:
        f.write('\n'.join(out))
    print('%s: %d const strings, stubs %08x / %08x (handlers %08x / %08x)' % (
        a.out, count, stub_server, stub_client, handler['server'][1], handler['client'][1]))


if __name__ == '__main__':
    main()
