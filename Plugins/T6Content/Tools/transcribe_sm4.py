"""Transcribes a retail vs_4_0 / ps_4_0 program (fxc /dumpbin /Lx disassembly) into HLSL, one statement
per instruction, for Ferrite material shaders (Source/T6Content/Content/T6SkyShader.cs) and UI materials.

The generalisation of transcribe_ps4.py to vertex programs, cube/3D sampling and flow control: every
temporary, input and output register is a `precise float4` holding the instruction's exact bit pattern
(comparison masks stay 0xffffffff/0 through asfloat/asuint), every source modifier (-, |x|) and swizzle is
kept, the destination write mask selects the lanes, _sat is saturate(), `exp` is exp2 (SM4 base-2), and
if_nz/else/endif become the same HLSL flow. The retail instruction is kept as a comment on each line so the
transcription can be audited against the disassembly.

usage: transcribe_sm4.py <program.asm from fxc /dumpbin /Lx> <binding map> [inputs] [indent]
  binding map: comma-separated register=expression entries for the constant buffer registers, textures and
  samplers, e.g. cb2[1]=skyBoxRotationSize,cb0[36]=T6ViewProjectionColumn(0),t0=colorMap,s0=colorMap
  (a sampler maps to the texture parameter whose <name>Sampler the engine declares).
  inputs: semicolon-separated v#=expression initialisers, e.g. "v0=float4(input.LocalPosition, 1.0f)".
Output: the statement list (declarations of r#/v#/o# first); the caller wraps it in the material function
and maps o# onto the material outputs.
"""
import re
import struct
import sys

LANES = 'xyzw'


def parse_operand(text):
    """Returns (negate, absolute, base, swizzle-or-None, literal-or-None)."""
    text = text.strip()
    negate = text.startswith('-')
    if negate:
        text = text[1:]
    absolute = text.startswith('|') and text.endswith('|')
    if absolute:
        text = text[1:-1]
    m = re.match(r'l\((.*)\)$', text)
    if m:
        parts = [p.strip() for p in m.group(1).split(',')]
        return negate, absolute, 'literal', None, parts
    m = re.match(r'([a-z]+\d*(?:\[\d+\])?)(?:\.([xyzw]+))?$', text)
    if not m:
        raise SystemExit(f'cannot parse operand {text!r}')
    return negate, absolute, m.group(1), m.group(2), None


def split_operands(text):
    out, depth, cur = [], 0, ''
    for ch in text:
        if ch == '(':
            depth += 1
        elif ch == ')':
            depth -= 1
        if ch == ',' and depth == 0:
            out.append(cur)
            cur = ''
        else:
            cur += ch
    if cur.strip():
        out.append(cur)
    return out


def literal_lane(value):
    """An immediate lane as HLSL (the exact bits: 9 significant digits round-trip a normal float32)."""
    if not value.startswith('0x'):
        raise SystemExit(f'disassemble with fxc /dumpbin /Lx (exact literals), got {value!r}')
    bits = int(value, 16)
    exponent = (bits >> 23) & 0xff
    if bits == 0:
        return '0.0f'
    if exponent == 0 or exponent == 0xff or bits == 0x80000000:
        return f'asfloat(0x{bits:08x}u)'
    number = struct.unpack('<f', struct.pack('<I', bits))[0]
    text = f'{number:.9g}'
    if 'e' not in text and '.' not in text:
        text += '.0'
    return text + 'f'


class Transcriber:
    def __init__(self, bindings, resource_lanes):
        self.bindings = bindings
        self.resource_lanes = resource_lanes

    def reg(self, base):
        if base.startswith('cb'):
            if base not in self.bindings:
                raise SystemExit(f'no binding for {base}')
            return f'({self.bindings[base]})'
        return base

    def source(self, operand, lanes):
        negate, absolute, base, swizzle, literal = parse_operand(operand)
        if literal is not None:
            vals = [literal[i] if len(literal) == 4 else literal[0] for i in lanes]
            expr = literal_lane(vals[0]) if len(vals) == 1 else \
                f'float{len(vals)}({", ".join(literal_lane(v) for v in vals)})'
        else:
            swz = swizzle or 'xyzw'
            if len(swz) == 1:
                swz = swz * 4
            expr = f'{self.reg(base)}.{"".join(swz[i] for i in lanes)}'
        if absolute:
            expr = f'abs({expr})'
        if negate:
            expr = f'-{expr}'
        return expr

    def translate(self, line):
        m = re.match(r'([a-z_0-9]+)\s*(.*)$', line.strip())
        op, rest = m.group(1), m.group(2)
        if op == 'ret':
            # The caller's wrapper reads the output registers after the program body.
            return '/* ret */'
        if op == 'if_nz':
            return f'if (asuint({self.source(rest, [0])}) != 0u) {{'
        if op == 'if_z':
            return f'if (asuint({self.source(rest, [0])}) == 0u) {{'
        if op == 'else':
            return '} else {'
        if op == 'endif':
            return '}'
        sat = op.endswith('_sat')
        if sat:
            op = op[:-4]
        ops = split_operands(rest)
        dm = re.match(r'(o\d|r\d+)\.([xyzw]+)$', ops[0].strip())
        if not dm:
            raise SystemExit(f'bad dest {ops[0]!r}')
        dreg, mask = dm.group(1), dm.group(2)
        lanes = [LANES.index(c) for c in mask]
        n = len(lanes)
        srcs = ops[1:]

        def S(i, ls=None):
            return self.source(srcs[i], lanes if ls is None else ls)

        def mask_of(cond):
            return f'asfloat(({cond}) ? 0xffffffffu : 0u)' if n == 1 else \
                f'asfloat(({cond}) ? (uint{n})0xffffffffu : (uint{n})0u)'

        unary = {'mov': '{0}', 'frc': 'frac({0})', 'round_ni': 'floor({0})', 'round_pi': 'ceil({0})',
                 'round_z': 'trunc({0})', 'sqrt': 'sqrt({0})', 'rsq': 'rsqrt({0})', 'exp': 'exp2({0})',
                 'log': 'log2({0})'}
        if op in unary:
            expr = unary[op].format(S(0))
        elif op == 'add':
            expr = f'{S(0)} + {S(1)}'
        elif op == 'mul':
            expr = f'{S(0)} * {S(1)}'
        elif op == 'div':
            expr = f'{S(0)} / {S(1)}'
        elif op == 'mad':
            expr = f'mad({S(0)}, {S(1)}, {S(2)})'
        elif op == 'min':
            expr = f'min({S(0)}, {S(1)})'
        elif op == 'max':
            expr = f'max({S(0)}, {S(1)})'
        elif op in ('dp2', 'dp3', 'dp4'):
            k = int(op[2])
            dot = f'dot({self.source(srcs[0], list(range(k)))}, {self.source(srcs[1], list(range(k)))})'
            expr = dot if n == 1 else f'(float{n})({dot})'
        elif op in ('lt', 'ge', 'eq', 'ne'):
            cmp = {'lt': '<', 'ge': '>=', 'eq': '==', 'ne': '!='}[op]
            expr = mask_of(f'{S(0)} {cmp} {S(1)}')
        elif op == 'and':
            expr = f'asfloat(asuint({S(0)}) & asuint({S(1)}))'
        elif op == 'movc':
            expr = f'((asuint({S(0)}) != 0u) ? {S(1)} : {S(2)})'
        elif op == 'iadd':
            expr = f'asfloat(asint({S(0)}) + asint({S(1)}))'
        elif op == 'itof':
            expr = f'(float{n if n > 1 else ""})(asint({S(0)}))'
        elif op in ('sample', 'sample_l'):
            # sample dest, coord, t#.swizzle, s# [, lod]. A texture bound as `@Function` is a template helper
            # called as Function(coord) / Function(coord, lod) (e.g. t15=@FerritePrimitiveReflection).
            _, _, tex, tswz, _ = parse_operand(srcs[1])
            _, _, smp, _, _ = parse_operand(srcs[2])
            coord = self.source(srcs[0], list(range(self.resource_lanes.get(tex, 2))))
            tswz = tswz or 'xyzw'
            eff = ''.join(tswz[i] for i in lanes)
            lod = f', {self.source(srcs[3], [0])}' if op == 'sample_l' else ''
            if self.bindings[tex].startswith('@'):
                expr = f'{self.bindings[tex][1:]}({coord}{lod}).{eff}'
            elif op == 'sample_l':
                expr = f'{self.bindings[tex]}.SampleLevel({self.bindings[smp]}Sampler, {coord}{lod}).{eff}'
            else:
                expr = f'{self.bindings[tex]}.Sample({self.bindings[smp]}Sampler, {coord}).{eff}'
        else:
            raise SystemExit(f'unsupported opcode {op}')
        if sat:
            expr = f'saturate({expr})'
        return f'{dreg}.{mask} = {expr};'


def main():
    if len(sys.argv) > 1 and sys.argv[1] == '--evaluate':
        return evaluate_main(sys.argv[2:])
    asm_path, binding_text = sys.argv[1], sys.argv[2]
    inputs = dict(item.split('=', 1) for item in sys.argv[3].split(';')) if len(sys.argv) > 3 and sys.argv[3] else {}
    indent = sys.argv[4] if len(sys.argv) > 4 else '    '
    bindings = dict(item.strip().split('=', 1) for item in split_operands(binding_text))
    lines = open(asm_path, encoding='utf-8').read().splitlines()
    temps, outputs, used_inputs, resource_lanes = 0, [], [], {}
    body = []
    started = False
    for raw in lines:
        s = raw.strip()
        if re.match(r'(vs|ps)_4_0$', s):
            started = True
            continue
        if not started or not s or s.startswith('//'):
            continue
        if s.startswith('dcl_temps'):
            temps = int(s.split()[1])
            continue
        m = re.match(r'dcl_resource_texture(cube|3d|2d)\b.*\b(t\d+)$', s)
        if m:
            resource_lanes[m.group(2)] = {'cube': 3, '3d': 3, '2d': 2}[m.group(1)]
            continue
        m = re.match(r'dcl_output(?:_siv)?\s+(o\d+)', s)
        if m:
            outputs.append(m.group(1))
            continue
        m = re.match(r'dcl_input(?:_ps)?\s+(?:linear\s+)?(v\d+)', s)
        if m:
            used_inputs.append(m.group(1))
            continue
        if s.startswith('dcl_'):
            continue
        body.append(s)
    t = Transcriber(bindings, resource_lanes)
    out = []
    for v in used_inputs:
        if v not in inputs:
            raise SystemExit(f'no initialiser for input {v}')
        out.append(f'{indent}precise float4 {v} = {inputs[v]};')
    if temps:
        out.append(f'{indent}precise float4 ' + ', '.join(f'r{i} = 0.0f' for i in range(temps)) + ';')
    if outputs:
        out.append(f'{indent}precise float4 ' + ', '.join(f'{o} = 0.0f' for o in outputs) + ';')
    translated = [(t.translate(s), s) for s in body]
    width = max(len(h) for h, _ in translated)
    depth = 0
    for hlsl, asm in translated:
        if hlsl.startswith('}'):
            depth -= 1
        pad = indent + '    ' * depth
        out.append(f'{pad}{hlsl.ljust(width)} // {asm}')
        if hlsl.endswith('{'):
            depth += 1
    print('\n'.join(out))


# ===== Evaluation: run a vs_4_0 / ps_4_0 / ps_5_0 program (fxc /dumpbin /Lx text) on the CPU =====
#
# The oracle half of the tool (T6ExecutionPlan.md G-B2c, G-B5-0): a retail program and a Ferrite material compiled
# with fxc are both executed by this one interpreter at the same fixed inputs, so a transcription can be compared
# against the retail program without a GPU. Semantics: every register lane holds 32 bits (floats as IEEE binary32,
# comparison masks 0xffffffff / 0); every float operation rounds to binary32 once (mad is a multiply then an add,
# each rounded: D3D10+ does not require fusion and the transcriptions write it unfused); dp# accumulates left to
# right; rsq / sqrt / exp (base 2) / log (base 2) are the correctly rounded binary32 results; _sat maps NaN to 0.
# Constant buffers are filled by the variable names of the program's reflection header (so a retail program and a
# compiled material are fed by name), textures are callbacks `sample(name, dimension, coordinate, lod)` keyed by the
# resource name of the reflection table.

def _f32(value):
    import numpy as np
    return np.float32(value)


class Program:
    """A parsed program: reflection (constant buffers by name, resources by slot, signatures) and the body."""

    def __init__(self, text):
        self.cbuffers = {}            # cbuffer name -> {variable: (offset bytes, size bytes)}
        self.bindings = {}            # (kind, slot) -> name, kind in cb/t/s
        self.inputs = {}              # (semantic, index) -> register
        self.outputs = {}             # (semantic, index) -> register
        self.dimensions = {}          # t# -> 2d / 3d / cube
        self.temps = 0
        self.body = []
        current, section = None, None
        for raw in text.splitlines():
            s = raw.strip()
            m = re.match(r'// cbuffer (\S+)$', s)
            if m:
                current = self.cbuffers.setdefault(m.group(1), {})
                continue
            m = re.match(r'//\s+(?:row_major\s+)?\w+\s+([A-Za-z_$][\w$]*)(?:\[(\d+)\])?;\s*// Offset:\s*(\d+) Size:\s*(\d+)', s)
            if m and current is not None:
                current[m.group(1)] = (int(m.group(3)), int(m.group(4)))
                continue
            if s.startswith('// Resource Bindings'):
                section = 'bindings'
                current = None
                continue
            if s.startswith('// Input signature'):
                section = 'in'
                continue
            if s.startswith('// Output signature'):
                section = 'out'
                continue
            m = re.match(r'// (\S+)\s+(cbuffer|texture|sampler)\s+\S+\s+\S+\s+(cb|t|s)(\d+)\s+\d+', s)
            if m and section == 'bindings':
                self.bindings[(m.group(3), int(m.group(4)))] = m.group(1)
                continue
            m = re.match(r'// (\w+)\s+(\d+)\s+[xyzw]+\s+(\d+)\s+', s)
            if m and section in ('in', 'out'):
                key = (m.group(1).upper(), int(m.group(2)))
                (self.inputs if section == 'in' else self.outputs)[key] = int(m.group(3))
                continue
            if not s or s.startswith('//') or re.match(r'(vs|ps)_[45]_[01]$', s):
                continue
            if s.startswith('dcl_temps'):
                self.temps = int(s.split()[1])
                continue
            m = re.match(r'dcl_resource_texture(cube|3d|2d)\b.*\b(t\d+)$', s)
            if m:
                self.dimensions[m.group(2)] = m.group(1)
                continue
            if s.startswith('dcl_'):
                continue
            self.body.append(s)


class Evaluator:
    """Executes a Program. `constants` maps variable names to float lists, `inputs` maps v# registers to 4 floats,
    `sample(name, dimension, coordinate4, lod)` returns 4 floats. Returns {o#: [4 floats]}."""

    def __init__(self, program, sample):
        self.program = program
        self.sample = sample

    def run(self, constants, inputs):
        import numpy as np
        self.discarded = False
        p = self.program
        regs = {}
        for slot_kind_name, slot in ((k, s) for (k, s) in p.bindings if k == 'cb'):
            name = p.bindings[('cb', slot)]
            words = np.zeros(4 * 4096, dtype=np.uint32)
            for variable, (offset, size) in p.cbuffers.get(name, {}).items():
                if variable not in constants:
                    continue
                values = np.asarray(constants[variable], dtype=np.float32).reshape(-1)
                count = min(size // 4, values.size)
                words[offset // 4: offset // 4 + count] = values[:count].view(np.uint32)
            regs[f'cb{slot}'] = words
        for register, value in inputs.items():
            regs[register] = np.asarray(value, dtype=np.float32).reshape(4).view(np.uint32).copy()
        for i in range(p.temps):
            regs[f'r{i}'] = np.zeros(4, dtype=np.uint32)
        outputs = {}
        stack = []                    # if/else: (taking this branch, any enclosing branch skipped)
        skipping = False
        for line in p.body:
            m = re.match(r'([a-z_0-9]+)\s*(.*)$', line)
            op, rest = m.group(1), m.group(2)
            if op in ('if_nz', 'if_z'):
                value = self._read(regs, rest, [0])[0]
                taken = (value != 0) if op == 'if_nz' else (value == 0)
                stack.append((taken, skipping))
                skipping = skipping or not taken
                continue
            if op == 'else':
                taken, outer = stack[-1]
                stack[-1] = (not taken, outer)
                skipping = outer or taken
                continue
            if op == 'endif':
                _, skipping = stack.pop()
                continue
            if skipping:
                continue
            if op in ('discard_nz', 'discard_z'):
                # Retail's pixel kill: the evaluation stops, the caller reads `discarded` (the stored value is undefined).
                value = self._read(regs, rest, [0])[0]
                if (value != 0) == (op == 'discard_nz'):
                    self.discarded = True
                    break
                continue
            if op == 'ret':
                break
            self._execute(regs, outputs, op, rest)
        return {name: value.view(np.float32).tolist() for name, value in outputs.items()}

    def _operand_bits(self, regs, operand, lanes):
        import numpy as np
        negate, absolute, base, swizzle, literal = parse_operand(operand)
        if literal is not None:
            values = [literal[i] if len(literal) == 4 else literal[0] for i in lanes]
            bits = np.array([int(v, 16) for v in values], dtype=np.uint32)
        else:
            m = re.match(r'(cb\d+)\[(\d+)\]$', base)
            if m:
                words = regs[m.group(1)][int(m.group(2)) * 4: int(m.group(2)) * 4 + 4]
            else:
                words = regs[base]
            swz = swizzle or 'xyzw'
            if len(swz) == 1:
                swz = swz * 4
            bits = np.array([words[LANES.index(swz[i])] for i in lanes], dtype=np.uint32)
        return bits, negate, absolute

    def _read(self, regs, operand, lanes):
        """Float lanes with the source modifiers applied."""
        import numpy as np
        bits, negate, absolute = self._operand_bits(regs, operand, lanes)
        values = bits.view(np.float32).copy()
        if absolute:
            values = np.abs(values)
        if negate:
            values = -values
        return values

    def _read_int(self, regs, operand, lanes):
        import numpy as np
        bits, negate, absolute = self._operand_bits(regs, operand, lanes)
        values = bits.view(np.int32).copy()
        if absolute:
            values = np.abs(values)
        if negate:
            values = -values
        return values

    def _execute(self, regs, outputs, op, rest):
        import numpy as np
        sat = op.endswith('_sat')
        if sat:
            op = op[:-4]
        ops = split_operands(rest)
        dm = re.match(r'(o\d+|r\d+)\.([xyzw]+)$', ops[0].strip())
        if not dm:
            raise SystemExit(f'bad dest {ops[0]!r}')
        dreg, mask = dm.group(1), dm.group(2)
        lanes = [LANES.index(c) for c in mask]
        srcs = ops[1:]
        F = lambda i, ls=None: self._read(regs, srcs[i], lanes if ls is None else ls)
        I = lambda i: self._read_int(regs, srcs[i], lanes)
        with np.errstate(all='ignore'):
            if op == 'mov':
                bits = self._operand_bits(regs, srcs[0], lanes)
                if bits[1] or bits[2] or sat:
                    result = F(0)
                else:
                    result = bits[0].view(np.float32)
            elif op == 'add':
                result = F(0) + F(1)
            elif op == 'mul':
                result = F(0) * F(1)
            elif op == 'div':
                result = F(0) / F(1)
            elif op == 'mad':
                result = (F(0) * F(1)).astype(np.float32) + F(2)
            elif op == 'min':
                a, b = F(0), F(1)
                result = np.where(np.isnan(a), b, np.where(np.isnan(b), a, np.minimum(a, b))).astype(np.float32)
            elif op == 'max':
                a, b = F(0), F(1)
                result = np.where(np.isnan(a), b, np.where(np.isnan(b), a, np.maximum(a, b))).astype(np.float32)
            elif op in ('dp2', 'dp3', 'dp4'):
                k = int(op[2])
                a, b = F(0, list(range(k))), F(1, list(range(k)))
                acc = np.float32(a[0] * b[0])
                for i in range(1, k):
                    acc = np.float32(acc + np.float32(a[i] * b[i]))
                result = np.full(len(lanes), acc, dtype=np.float32)
            elif op == 'rsq':
                result = (1.0 / np.sqrt(F(0).astype(np.float64))).astype(np.float32)
            elif op == 'rcp':
                result = (np.float32(1.0) / F(0)).astype(np.float32)
            elif op == 'sqrt':
                result = np.sqrt(F(0))
            elif op == 'exp':
                result = np.exp2(F(0).astype(np.float64)).astype(np.float32)
            elif op == 'log':
                result = np.log2(F(0).astype(np.float64)).astype(np.float32)
            elif op == 'frc':
                x = F(0)
                result = (x - np.floor(x)).astype(np.float32)
            elif op in ('round_ni', 'round_pi', 'round_z', 'round_ne'):
                fn = {'round_ni': np.floor, 'round_pi': np.ceil, 'round_z': np.trunc, 'round_ne': np.rint}[op]
                result = fn(F(0)).astype(np.float32)
            elif op in ('lt', 'ge', 'eq', 'ne'):
                a, b = F(0), F(1)
                cond = {'lt': a < b, 'ge': a >= b, 'eq': a == b, 'ne': a != b}[op]
                result = np.where(cond, np.uint32(0xffffffff), np.uint32(0)).astype(np.uint32).view(np.float32)
            elif op in ('ilt', 'ige', 'ieq', 'ine'):
                a, b = I(0), I(1)
                cond = {'ilt': a < b, 'ige': a >= b, 'ieq': a == b, 'ine': a != b}[op]
                result = np.where(cond, np.uint32(0xffffffff), np.uint32(0)).astype(np.uint32).view(np.float32)
            elif op in ('and', 'or', 'xor'):
                a = self._operand_bits(regs, srcs[0], lanes)[0]
                b = self._operand_bits(regs, srcs[1], lanes)[0]
                result = {'and': a & b, 'or': a | b, 'xor': a ^ b}[op].astype(np.uint32).view(np.float32)
            elif op == 'not':
                result = (~self._operand_bits(regs, srcs[0], lanes)[0]).astype(np.uint32).view(np.float32)
            elif op == 'movc':
                cond = self._operand_bits(regs, srcs[0], lanes)[0]
                a = self._operand_bits(regs, srcs[1], lanes)
                b = self._operand_bits(regs, srcs[2], lanes)
                pick = lambda o, i: F(i) if (o[1] or o[2]) else o[0].view(np.float32)
                result = np.where(cond != 0, pick(a, 1), pick(b, 2)).astype(np.float32)
            elif op in ('iadd', 'imul', 'imax', 'imin'):
                a, b = I(0), I(1)
                result = {'iadd': a + b, 'imul': a * b, 'imax': np.maximum(a, b), 'imin': np.minimum(a, b)}[op]
                result = result.astype(np.int32).view(np.float32)
            elif op in ('ishl', 'ishr', 'ushr'):
                a, b = I(0), I(1) & 31
                result = {'ishl': (a.astype(np.uint32) << b.astype(np.uint32)).view(np.int32),
                          'ishr': a >> b,
                          'ushr': (a.astype(np.uint32) >> b.astype(np.uint32)).view(np.int32)}[op]
                result = np.asarray(result).astype(np.int32).view(np.float32)
            elif op == 'itof':
                result = I(0).astype(np.float32)
            elif op == 'utof':
                result = self._operand_bits(regs, srcs[0], lanes)[0].astype(np.float32)
            elif op in ('ftoi', 'ftou'):
                x = np.trunc(F(0))
                result = (x.astype(np.int64).astype(np.int32) if op == 'ftoi'
                          else x.astype(np.int64).astype(np.uint32).view(np.int32)).view(np.float32)
            elif op in ('sample', 'sample_l'):
                _, _, tex, tswz, _ = parse_operand(srcs[1])
                dimension = self.program.dimensions[tex]
                name = self.program.bindings[('t', int(tex[1:]))]
                coordinate = self._read(regs, srcs[0], [0, 1, 2, 3])
                lod = float(self._read(regs, srcs[3], [0])[0]) if op == 'sample_l' else None
                texel = np.asarray(self.sample(name, dimension, coordinate.tolist(), lod), dtype=np.float32)
                tswz = tswz or 'xyzw'
                result = np.array([texel[LANES.index(tswz[i])] for i in lanes], dtype=np.float32)
            else:
                raise SystemExit(f'evaluator: unsupported opcode {op}')
            result = np.asarray(result, dtype=np.float32).reshape(-1)
            if sat:
                result = np.where(np.isnan(result), np.float32(0), np.clip(result, 0, 1)).astype(np.float32)
        target = outputs.setdefault(dreg, np.zeros(4, dtype=np.uint32)) if dreg.startswith('o') else regs[dreg]
        bits = result.view(np.uint32)
        for i, lane in enumerate(lanes):
            target[lane] = bits[i]


def evaluate_main(args):
    """--evaluate <program.asm> <inputs.json>: inputs {"constants": {name: [floats]}, "inputs": {"v3": [4 floats]},
    "textures": {name: [4 floats]}} (a texture is a constant colour here); prints {o#: [floats]} as JSON."""
    import json
    program = Program(open(args[0], encoding='utf-8').read())
    data = json.load(open(args[1], encoding='utf-8'))
    textures = data.get('textures', {})
    result = Evaluator(program, lambda name, dimension, coordinate, lod: textures[name]).run(
        data.get('constants', {}), data.get('inputs', {}))
    print(json.dumps(result))


if __name__ == '__main__':
    main()
