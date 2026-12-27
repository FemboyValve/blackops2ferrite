"""Generate Source/T6Content/Hks/HksLayout.g.cs: retail t6mp (x86) sizes and member offsets of the HavokScript VM
and LUI data structures.

The values come from the MSVC x86 compiler, not from hand arithmetic (T6HksPortContract.md, "Layouts"). The script
parses the reference C++ headers of the BlackOps2 reconstruction,

    modules/hks_pc/hks_types.h        the VM (HksObject, HksTable, lua_State, global_State, ...)
    modules/lui_pc/lui.h              LUI core (LUIElement, LUIAnimationState, LUIPool, RootUserData, ...)
    modules/lui_pc/lui_heap.h         LUI_EmergencyGCFailure (no types)
    modules/lui_cod_pc/lui_cod.h      LUI_CoD (the UIExpression operand stack, callout data)
    modules/lui_cod_pc/lui_cod_heap.h LUI_alloc / LUI_NeedMoreMemory (no types)

plus the file-local dlmalloc layouts of modules/hks_pc/hks_heap.cpp (hks_malloc_chunk, hks_malloc_tree_chunk,
hks_malloc_segment, hks_malloc_state, copied verbatim with their static_asserts), emits a C++ translation unit that
includes the headers exactly as the reference builds them and prints sizeof/offsetof for every struct and union,
compiles it for x86 and turns the output into C# constants: static class HL, one nested class per type,
HL.<Type>.Size and HL.<Type>.<member> (same identifier conventions as generate_layout.py / class L).

Members of anonymous unions/structs are addressed through the enclosing type (as C++ does); members of a NAMED
nested aggregate are emitted as <outer>_<inner> (LUI_CoD_Operand.internals_string). Bitfields are skipped. The
LUIPool<T, N> instantiations are emitted under their typedef names (LUIElementPool, ...).

Verification: the headers' own static_asserts are compiled in, and every member whose comment cites its offset
(`// +0x1cc ...`, `// [4] ...` word index in HksStateSettings) is checked against the compiler; a mismatch fails the
generation.

Usage (from any directory):
    python generate_hks_layout.py <BlackOps2 checkout> [output .cs]

Requires Python 3 and the MSVC x86 toolchain (vcvars32.bat), located through the checkout's tools/msvc_env.py.
The generated file is committed; rerun only when the reference headers change.
"""
import pathlib
import re
import subprocess
import sys
import tempfile

CSHARP_KEYWORDS = {
    'abstract', 'as', 'base', 'bool', 'break', 'byte', 'case', 'catch', 'char', 'checked', 'class', 'const',
    'continue', 'decimal', 'default', 'delegate', 'do', 'double', 'else', 'enum', 'event', 'explicit', 'extern',
    'false', 'finally', 'fixed', 'float', 'for', 'foreach', 'goto', 'if', 'implicit', 'in', 'int', 'interface',
    'internal', 'is', 'lock', 'long', 'namespace', 'new', 'null', 'object', 'operator', 'out', 'override',
    'params', 'private', 'protected', 'public', 'readonly', 'ref', 'return', 'sbyte', 'sealed', 'short', 'sizeof',
    'stackalloc', 'static', 'string', 'struct', 'switch', 'this', 'throw', 'true', 'try', 'typeof', 'uint', 'ulong',
    'unchecked', 'unsafe', 'ushort', 'using', 'virtual', 'void', 'volatile', 'while',
}

HEADERS = ['hks_pc/hks_types.h', 'lui_pc/lui.h', 'lui_pc/lui_heap.h', 'lui_cod_pc/lui_cod.h',
           'lui_cod_pc/lui_cod_heap.h']

AGGREGATE = re.compile(r'^(struct|union)\s+([A-Za-z_]\w*)\s*\{\s*$')
NESTED_OPEN = re.compile(r'^(struct|union)\s*\{\s*$')
NESTED_CLOSE = re.compile(r'^\}\s*([A-Za-z_]\w*)?\s*;\s*$')
MEMBER_NAME = re.compile(r'([A-Za-z_]\w*)\s*(?:\[[^\]]*\]\s*)*;\s*$')
FUNC_PTR_NAME = re.compile(r'\(\s*[\w\s]*\*\s*([A-Za-z_]\w*)\s*\)\s*\(')
POOL_TYPEDEF = re.compile(r'^typedef\s+LUIPool<[^>]*>\s+([A-Za-z_]\w*)\s*;', re.M)
CITED_OFFSET = re.compile(r'^\s*\+\s*(?:0x)?([0-9a-fA-F]+)\b')
CITED_WORD = re.compile(r'^\s*\[(\d+)\]')


def split_comment(line):
    code, _, comment = line.partition('//')
    return code.strip(), comment


def parse(text):
    """Returns {name: (kind, [(member path, cited offset or None)])} for every top-level struct/union definition."""
    types = {}
    lines = text.splitlines()
    i = 0
    while i < len(lines):
        match = AGGREGATE.match(split_comment(lines[i])[0]) if not lines[i].startswith(' ') else None
        if not match or (i > 0 and lines[i - 1].strip().startswith('template')):
            i += 1
            continue
        kind, name = match.groups()
        members = []
        # Stack of pending nested aggregates: (index into members where it starts, cited offset of its close line).
        nested = []
        i += 1
        while not lines[i].startswith('};'):
            code, comment = split_comment(lines[i])
            i += 1
            # One-line nested aggregates (`struct { ... } *locvars;`) collapse to their declarator.
            code = re.sub(r'(struct|union)\s*\{[^{}]*\}', 'X', code)
            if not code or code.startswith('/*'):
                continue
            if NESTED_OPEN.match(code):
                nested.append(len(members))
                continue
            close = NESTED_CLOSE.match(code)
            if close:
                start = nested.pop()
                inner = close.group(1)
                if inner:
                    # A named nested aggregate: its members are reached through it.
                    for k in range(start, len(members)):
                        path, _ = members[k]
                        members[k] = (f'{inner}.{path}', None)
                    members.insert(start, (inner, cited(comment)))
                continue
            if re.search(r':\s*\d+\s*;\s*$', code):
                continue  # bitfield
            m = FUNC_PTR_NAME.search(code) or MEMBER_NAME.search(code)
            if not m:
                raise ValueError(f'cannot parse member of {name}: {code}')
            members.append((m.group(1), cited(comment)))
        types[name] = (kind, members)
        i += 1
    return types


def cited(comment):
    m = CITED_OFFSET.match(comment)
    if m:
        return int(m.group(1), 16)
    m = CITED_WORD.match(comment)
    if m:
        return int(m.group(1)) * 4
    return None


def heap_structs(heap_cpp):
    """The dlmalloc layouts of hks_heap.cpp: from `struct hks_malloc_chunk {` through its static_assert block."""
    start = heap_cpp.index('struct hks_malloc_chunk {')
    end = heap_cpp.index('#endif', heap_cpp.index('static_assert(sizeof(hks_malloc_state)')) + len('#endif')
    return heap_cpp[start:end]


def csharp_ident(name, enclosing):
    if name == enclosing or name == 'Size':
        name += '_'
    return '@' + name if name in CSHARP_KEYWORDS else name


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 2
    root = pathlib.Path(sys.argv[1]).resolve()
    output = pathlib.Path(sys.argv[2]) if len(sys.argv) > 2 else \
        pathlib.Path(__file__).resolve().parent.parent / 'Source' / 'T6Content' / 'Hks' / 'HksLayout.g.cs'
    modules = root / 'Game' / 'Client' / 'Executable' / 'modules'

    heap_text = heap_structs((modules / 'hks_pc' / 'hks_heap.cpp').read_text(encoding='utf-8', errors='replace'))
    types = {}
    order = []
    pools = []
    for header in HEADERS:
        text = (modules / header).read_text(encoding='utf-8', errors='replace')
        parsed = parse(text)
        for name in parsed:
            if name in types:
                raise ValueError(f'{name} defined twice')
            order.append(name)
        types.update(parsed)
        pools += POOL_TYPEDEF.findall(text)
        if header == 'hks_pc/hks_types.h':
            heap = parse(heap_text)
            order += list(heap)
            types.update(heap)
    for pool in pools:
        types[pool] = ('struct', [('data', None), ('next', None), ('freeHead', None), ('generation', None)])
        order.append(pool)

    cpp = ['#include <stdio.h>']
    for header in HEADERS:
        cpp.append(f'#include "{(modules / header).as_posix()}"')
        if header == 'hks_pc/hks_types.h':
            cpp.append(heap_text)
    cpp += ['#define LAYOUT_OFFSETOF(s, m) ((unsigned)(unsigned long)&(((s *)0)->m))', 'int main() {']
    for name in order:
        cpp.append(f'  printf("T {name} %u\\n", (unsigned)sizeof({name}));')
        for member, _ in types[name][1]:
            cpp.append(f'  printf("M {name} {member} %u\\n", LAYOUT_OFFSETOF({name}, {member}));')
    cpp += ['  return 0;', '}']

    sys.path.insert(0, str(root / 'tools'))
    import msvc_env  # noqa: E402  (the checkout's own x86 toolchain locator)

    with tempfile.TemporaryDirectory() as tmp:
        tmp = pathlib.Path(tmp)
        (tmp / 'hks_layout.cpp').write_text('\n'.join(cpp), encoding='utf-8')
        code, text = msvc_env.run_cl(['/EHsc', '/W3', '/wd4200', 'hks_layout.cpp', '/Fe:hks_layout.exe'], cwd=tmp)
        if code != 0:
            print(text[-6000:])
            return 1
        result = subprocess.run([str(tmp / 'hks_layout.exe')], capture_output=True, text=True, check=True).stdout

    sizes, offsets = {}, {}
    for line in result.splitlines():
        parts = line.split()
        if parts[0] == 'T':
            sizes[parts[1]] = int(parts[2])
        else:
            offsets.setdefault(parts[1], []).append((parts[2], int(parts[3])))

    checked, mismatches = 0, []
    for name in order:
        for (member, cite), (_, offset) in zip(types[name][1], offsets.get(name, [])):
            if cite is None:
                continue
            checked += 1
            if cite != offset:
                mismatches.append(f'{name}.{member}: comment cites +0x{cite:x}, compiler says +0x{offset:x}')
    if mismatches:
        print('\n'.join(mismatches))
        return 1

    out = ['// <auto-generated>',
           '// Generated by Tools/generate_hks_layout.py from the BlackOps2 reconstruction headers',
           '// (hks_types.h, lui.h, lui_heap.h, lui_cod.h, lui_cod_heap.h, and the dlmalloc layouts of hks_heap.cpp),',
           '// compiled with MSVC x86: retail t6mp struct sizes and member offsets. Do not edit by hand.',
           f'// {len(order)} types; {checked} offsets cited in the header comments verified.',
           '// </auto-generated>',
           '#pragma warning disable IDE1006, CS8981',
           'namespace T6.Content.Hks;',
           '',
           'internal static class HL',
           '{']
    for name in order:
        out.append(f'    internal static class {csharp_ident(name, "HL")}')
        out.append('    {')
        out.append(f'        public const int Size = {sizes[name]};')
        for member, offset in offsets.get(name, []):
            out.append(f'        public const int {csharp_ident(member.replace(".", "_"), name)} = {offset};')
        out.append('    }')
    out.append('}')
    output.write_text('\n'.join(out) + '\n', encoding='utf-8')
    print(f'{len(order)} types, {checked} cited offsets verified -> {output}')
    return 0


if __name__ == '__main__':
    sys.exit(main())
