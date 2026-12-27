"""Generate Source/T6Content/Loader/Layout.g.cs (and DbLoad.Vars.g.cs beside it): retail T6 PC (x86) struct sizes and member offsets.

The values come from the MSVC x86 compiler, not from hand arithmetic: this script parses the recovered,
PDB-exact type header of the BlackOps2 reconstruction (Engine/Include/ghidra_types.h, pack(1) with explicit
padding), emits a C++ translation unit that prints sizeof/offsetof for every struct and union reachable from the
retail zone loader (db_load.obj), compiles it for x86 and turns the output into C# constants.

Usage (from any directory):
    python generate_layout.py <BlackOps2 checkout> [output .cs]

Requires Python 3 and the MSVC x86 toolchain (vcvars32.bat), located through the checkout's tools/msvc_env.py.
The generated file is committed; rerun only when the recovered header changes.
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

AGGREGATE = re.compile(r'^(struct|union)\s+([A-Za-z_$][\w$]*)\s*\{\s*$')
MEMBER_NAME = re.compile(r'([A-Za-z_]\w*)\s*(?:\[[^\]]*\]\s*)*(?::\s*\d+\s*)?;\s*$')
FUNC_PTR_NAME = re.compile(r'\(\s*[\w\s]*\*\s*([A-Za-z_]\w*)\s*\)')
IDENT = re.compile(r'[A-Za-z_$][\w$]*')


def parse(header_text):
    types = {}
    lines = header_text.splitlines()
    i = 0
    while i < len(lines):
        match = AGGREGATE.match(lines[i])
        if not match:
            i += 1
            continue
        kind, name = match.groups()
        members = []
        i += 1
        while not lines[i].startswith('};'):
            line = lines[i].strip()
            i += 1
            # Anonymous nested aggregates: their members are addressable through the enclosing type.
            if not line or line.startswith('//') or line.startswith('/*') or line in ('struct {', 'union {', '};'):
                continue
            if re.fullmatch(r'\w+\s*:\s*\d+\s*;', line):
                continue
            is_bitfield = re.search(r':\s*\d+\s*;\s*$', line) is not None
            fp = FUNC_PTR_NAME.search(line)
            m = fp or MEMBER_NAME.search(line)
            if not m:
                members.append((None, line, []))
                continue
            member = m.group(1)
            refs = [t for t in IDENT.findall(line.split(member)[0])]
            members.append((member, is_bitfield, refs))
        types[name] = (kind, members)
        i += 1
    return types


TYPEDEF = re.compile(r'^typedef\s+(?:struct\s+|union\s+)?([A-Za-z_$][\w$]*)\s+([A-Za-z_$][\w$]*)\s*;')


def parse_typedefs(header_text):
    """Plain aliases such as `typedef windowDef_t Window;` (members often use the alias)."""
    aliases = {}
    for line in header_text.splitlines():
        match = TYPEDEF.match(line)
        if match:
            aliases[match.group(2)] = match.group(1)
    return aliases


def resolve(name, types, aliases):
    seen = set()
    while name not in types and name in aliases and name not in seen:
        seen.add(name)
        name = aliases[name]
    return name if name in types else None


def closure(types, aliases, roots):
    seen = set()
    stack = [t for t in (resolve(r, types, aliases) for r in roots) if t]
    while stack:
        name = stack.pop()
        if name in seen:
            continue
        seen.add(name)
        for _, _, refs in types[name][1]:
            for ref in refs:
                target = resolve(ref, types, aliases)
                if target and target not in seen:
                    stack.append(target)
    return seen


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
        pathlib.Path(__file__).resolve().parent.parent / 'Source' / 'T6Content' / 'Loader' / 'Layout.g.cs'
    include = root / 'Engine' / 'Include'
    header_text = (include / 'ghidra_types.h').read_text(encoding='utf-8', errors='replace')
    types = parse(header_text)
    aliases = parse_typedefs(header_text)

    loader_source = ''.join(p.read_text(encoding='utf-8', errors='replace')
                            for p in sorted((root / 'Engine' / 'Modules').glob('db_load.obj_*/*.cpp')))
    # Every identifier the loader spells, plus the type named by each `var<Type>` global (the decompiler names
    # a loader's current-object pointer after the type it walks, e.g. varwindowDef_t).
    identifiers = set(IDENT.findall(loader_source))
    roots = identifiers | {name[3:] for name in identifiers if name.startswith('var')}
    roots |= {'XFile', 'XAssetList', 'XAsset', 'ScriptStringList'}
    # Types the plugin reads when it extracts loaded assets (vertex streams, placements, collision
    # leaves); the loader only streams them as raw bytes, so they are not reachable from it.
    roots |= {'GfxPackedWorldVertex', 'GfxWorldVertex', 'GfxPackedVertex', 'GfxPackedPlacement', 'cLeaf_s',
              'cLeafBrushNode_s', 'srfTriangles_t', 'GfxStreamedPartInfo'}
    wanted = sorted(closure(types, aliases, roots))
    for name in wanted:
        bad = [line for member, line, _ in types[name][1] if member is None]
        if bad:
            raise ValueError(f'cannot parse member of {name}: {bad[0]}')

    # No CRT headers: the retail PDB types redefine CRT vocabulary (_iobuf, mbstate_t, ...).
    cpp = ['#define _INC_MALLOC', '#include <emmintrin.h>', '#include "ghidra_primitives.h"',
           '#include "ghidra_types.h"', 'extern "C" int __cdecl printf(const char *, ...);',
           '#define LAYOUT_OFFSETOF(s, m) ((unsigned)(unsigned long)&(((s *)0)->m))', 'int main() {']
    for name in wanted:
        cpp.append(f'  printf("T {name} %u\\n", (unsigned)sizeof({name}));')
        for member, is_bitfield, _ in types[name][1]:
            if not is_bitfield:
                cpp.append(f'  printf("M {name} {member} %u\\n", LAYOUT_OFFSETOF({name}, {member}));')
    cpp += ['  return 0;', '}']

    sys.path.insert(0, str(root / 'tools'))
    import msvc_env  # noqa: E402  (the checkout's own x86 toolchain locator)

    with tempfile.TemporaryDirectory() as tmp:
        tmp = pathlib.Path(tmp)
        (tmp / 'layout.cpp').write_text('\n'.join(cpp), encoding='utf-8')
        code, text = msvc_env.run_cl(['/EHsc', '/w', '/MD', f'/I{include}', 'layout.cpp', '/Fe:layout.exe', '/link', 'legacy_stdio_definitions.lib', 'ucrt.lib', 'vcruntime.lib', 'msvcrt.lib'], cwd=tmp)
        if code != 0:
            print(text[-6000:])
            return 1
        result = subprocess.run([str(tmp / 'layout.exe')], capture_output=True, text=True, check=True).stdout

    sizes, offsets = {}, {}
    for line in result.splitlines():
        parts = line.split()
        if parts[0] == 'T':
            sizes[parts[1]] = int(parts[2])
        else:
            offsets.setdefault(parts[1], []).append((parts[2], int(parts[3])))

    out = ['// <auto-generated>',
           '// Generated by tools/generate_layout.py from the PDB-exact recovered T6 PC type header.',
           '// Retail x86 struct sizes and member offsets reachable from the zone loader (db_load.obj).',
           '// Do not edit by hand.',
           '// </auto-generated>',
           '#pragma warning disable IDE1006, CS8981',
           'namespace T6.Content.Loader;',
           '',
           'internal static class L',
           '{']
    for name in wanted:
        cs_name = name.replace('$', '_')
        out.append(f'    internal static class {csharp_ident(cs_name, "L")}')
        out.append('    {')
        out.append(f'        public const int Size = {sizes[name]};')
        for member, offset in offsets.get(name, []):
            out.append(f'        public const int {csharp_ident(member, cs_name)} = {offset};')
        out.append('    }')
    out.append('}')
    output.write_text('\n'.join(out) + '\n', encoding='utf-8')
    print(f'{len(wanted)} types -> {output}')

    # The loader's `var*` globals: each is the current-object pointer of one Load_* family.
    # varScriptStringList is t6mp-only: its DB_LoadXFile (0069a920) sets it; the server's db_load.obj never does.
    names = sorted((set(re.findall(r'\bvar[A-Za-z_]\w*', loader_source)) - {'var', 'variable', 'various'})
                   | {'varScriptStringList'})
    vars_out = ['// <auto-generated>',
                "// Generated by tools/generate_layout.py: the retail zone loader's var* globals (db_load.obj).",
                '// Each holds a flat zone-memory address (0 = null). Do not edit by hand.',
                '// </auto-generated>',
                '#pragma warning disable IDE1006, IDE0044, CS0169, CS0414, CS0649',
                'namespace T6.Content.Loader;',
                '',
                'internal sealed partial class DbLoad',
                '{']
    vars_out += [f'    uint {name};' for name in names]
    vars_out.append('}')
    vars_path = output.parent / 'DbLoad.Vars.g.cs'
    vars_path.write_text('\n'.join(vars_out) + '\n', encoding='utf-8')
    print(f'{len(names)} loader globals -> {vars_path}')
    return 0


if __name__ == '__main__':
    sys.exit(main())
