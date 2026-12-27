"""Transcribes a retail ps_4_0 pixel shader (fxc /dumpbin disassembly) into HLSL, one statement per
instruction, for the T6 front end's UI materials (Source/T6Content/Ferrite/LuiSpecialShaders.cs).

Every temporary register is a float4 holding the instruction's exact bit pattern (comparison masks
stay 0xffffffff/0 through asfloat/asuint), every source modifier (-, |x|) and swizzle is kept, the
destination write mask selects the lanes, and _sat is saturate(). The retail instruction is kept as
a comment on each line so the transcription can be audited against the disassembly.

usage: transcribe_ps4.py <shader.asm from fxc /dumpbin /Lx> <binding map> [--inputs map] [--outputs map]
  binding map: comma-separated register=name entries for the constant buffer registers (of any
  buffer: cb0[103]=filterTap0, cb1[23]=scriptVector0, cb2[1]=ui3dUVSetup0), textures and samplers,
  e.g. cb2[0]=gameTime,cb2[1]=GlobePos,t0=Lookup2,t1=PlusTile,s1=PlusTile,s2=Lookup2
  (a sampler maps to the texture parameter whose <name>Sampler the engine declares).
Pixel shaders (ps_4_0): the inputs default to the sw4_2d layout, v0 = TEXCOORD0 (the vertex colour;
  FerriteUiMaterialInput.Color), v1 = TEXCOORD1 (UV). --inputs maps each input register to the
  FerriteUiMaterialInput field that carries it (what the retail vertex shader writes to that
  semantic): Color, UV or CustomizedUV0..7, e.g. --inputs v1=Color,v2=UV.
Vertex shaders (vs_4_0): the body of `void MainVS(FerriteUiMaterialVertex vertex, inout
  FerriteUiMaterialInput output)`, the material's Customized UVs (docs/csharp_scripting.md "UI
  materials"). --inputs maps input registers to vertex fields (UV, Color); --outputs maps output
  registers to FerriteUiMaterialInput fields (CustomizedUV0..7). SV_Position (o0) is the engine's:
  the canvas places the vertices in target pixels as the retail 2D projection does, so the
  instructions that only feed o0 (the world-view-projection rows) are dropped by a liveness pass;
  every other instruction is transcribed one to one.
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
    """An immediate lane as HLSL. /Lx disassembly gives the exact bits: a finite, normal (or zero)
    float is printed with 9 significant digits (float32 round-trips exactly), anything else as the
    bit pattern."""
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
    def __init__(self, bindings, ret='return o0;'):
        self.bindings = bindings
        self.temps = 0
        self.ret = ret

    def reg(self, base):
        if base.startswith('cb'):
            if base not in self.bindings:
                raise SystemExit(f'no binding for {base}')
            return self.bindings[base]
        return base

    def source(self, operand, lanes):
        """HLSL for `operand` restricted to destination lanes `lanes` (list of lane indices)."""
        negate, absolute, base, swizzle, literal = parse_operand(operand)
        if literal is not None:
            vals = [literal[i] if len(literal) == 4 else literal[0] for i in lanes]
            if len(vals) == 1:
                expr = literal_lane(vals[0])
            else:
                expr = f'float{len(vals)}({", ".join(literal_lane(v) for v in vals)})'
        else:
            swz = swizzle or 'xyzw'
            if len(swz) == 1:
                swz = swz * 4
            eff = ''.join(swz[i] for i in lanes)
            expr = f'{self.reg(base)}.{eff}'
        if absolute:
            expr = f'abs({expr})'
        if negate:
            expr = f'-{expr}'
        return expr

    def translate(self, line):
        line = line.strip()
        m = re.match(r'([a-z_0-9]+)\s*(.*)$', line)
        op, rest = m.group(1), m.group(2)
        sat = op.endswith('_sat')
        if sat:
            op = op[:-4]
        ops = split_operands(rest)
        if op == 'ret':
            return self.ret
        if op == 'if_nz':
            return f'if (asuint({self.source(ops[0], [0])}) != 0u) {{'
        if op == 'else':
            return '} else {'
        if op == 'endif':
            return '}'
        if op == 'sincos':
            # DXBC sincos writes sine then cosine. HLSL's intrinsic preserves
            # the single input evaluation and simultaneous output semantics.
            sine, cosine = ops[0].strip(), ops[1].strip()
            sm = re.fullmatch(r'(?:r\d+|o\d+)\.([xyzw]+)', sine)
            cm = re.fullmatch(r'(?:r\d+|o\d+)\.([xyzw]+)', cosine)
            if not sm or not cm or sm.group(1) != cm.group(1):
                raise SystemExit('sincos requires matching non-null destination masks')
            return f'sincos({self.source(ops[2], [LANES.index(c) for c in sm.group(1)])}, {sine}, {cosine});'
        dest = ops[0].strip()
        dm = re.match(r'(o\d+|r\d+)\.([xyzw]+)$', dest)
        if not dm:
            raise SystemExit(f'bad dest {dest!r}')
        dreg, mask = dm.group(1), dm.group(2)
        lanes = [LANES.index(c) for c in mask]
        n = len(lanes)
        srcs = ops[1:]

        def S(i, ls=None):
            return self.source(srcs[i], lanes if ls is None else ls)

        if op == 'mov':
            expr = S(0)
        elif op == 'add':
            expr = f'{S(0)} + {S(1)}'
        elif op == 'mul':
            expr = f'{S(0)} * {S(1)}'
        elif op == 'mad':
            expr = f'mad({S(0)}, {S(1)}, {S(2)})'
        elif op == 'min':
            expr = f'min({S(0)}, {S(1)})'
        elif op == 'max':
            expr = f'max({S(0)}, {S(1)})'
        elif op == 'frc':
            expr = f'frac({S(0)})'
        elif op == 'round_ni':
            expr = f'floor({S(0)})'
        elif op == 'sqrt':
            expr = f'sqrt({S(0)})'
        elif op == 'rsq':
            expr = f'rsqrt({S(0)})'
        elif op == 'log':
            expr = f'log2({S(0)})'
        elif op == 'exp':
            expr = f'exp2({S(0)})'
        elif op == 'div':
            expr = f'{S(0)} / {S(1)}'
        elif op in ('dp2', 'dp3', 'dp4'):
            k = int(op[2])
            ls = list(range(k))
            dot = f'dot({self.source(srcs[0], ls)}, {self.source(srcs[1], ls)})'
            expr = dot if n == 1 else f'(float{n})({dot})'
        elif op in ('ge', 'lt'):
            # Per-lane 0xffffffff / 0 masks, kept as bit patterns.
            comparison = '>=' if op == 'ge' else '<'
            expr = f'asfloat(({S(0)} {comparison} {S(1)}) ? 0xffffffffu : 0u)' if n == 1 else \
                   f'asfloat(({S(0)} {comparison} {S(1)}) ? (uint{n})0xffffffffu : (uint{n})0u)'
        elif op == 'and':
            expr = f'asfloat(asuint({S(0)}) & asuint({S(1)}))'
        elif op == 'movc':
            cond = f'asuint({S(0)}) != 0u'
            expr = f'(({cond}) ? {S(1)} : {S(2)})'
        elif op == 'sample':
            # sample dest, coord, t#.swizzle, s#
            _, _, tex, tswz, _ = parse_operand(srcs[1])
            _, _, smp, _, _ = parse_operand(srcs[2])
            texture = self.bindings[tex]
            sampler = self.bindings[smp] + 'Sampler'
            coord = self.source(srcs[0], [0, 1])
            tswz = tswz or 'xyzw'
            eff = ''.join(tswz[i] for i in lanes)
            expr = f'{texture}.Sample({sampler}, {coord}).{eff}'
        else:
            raise SystemExit(f'unsupported opcode {op}')
        if sat:
            expr = f'saturate({expr})'
        return f'{dreg}.{mask} = {expr};'


def registers_written(line):
    """(register, lanes) the instruction writes; None for ret."""
    m = re.match(r'([a-z_0-9]+)\s*(.*)$', line.strip())
    if m.group(1) == 'ret':
        return None
    dest = split_operands(m.group(2))[0].strip()
    dm = re.match(r'(o\d+|r\d+)\.([xyzw]+)$', dest)
    return dm.group(1), set(dm.group(2))


def registers_read(line):
    """{temporary register: lanes} the instruction's sources read."""
    m = re.match(r'([a-z_0-9]+)\s*(.*)$', line.strip())
    op, rest = m.group(1), m.group(2)
    if op == 'ret':
        return {}
    op = op[:-4] if op.endswith('_sat') else op
    ops = split_operands(rest)
    dest_lanes = re.match(r'(?:o\d+|r\d+)\.([xyzw]+)$', ops[0].strip()).group(1)
    reads = {}
    for index, operand in enumerate(ops[1:]):
        _, _, base, swizzle, literal = parse_operand(operand)
        if literal is not None or not base.startswith('r'):
            continue
        swz = swizzle or 'xyzw'
        if len(swz) == 1:
            swz = swz * 4
        if op in ('dp2', 'dp3', 'dp4'):
            lanes = set(swz[:int(op[2])])
        elif op == 'sample' and index == 0:
            lanes = set(swz[:2])
        else:
            lanes = {swz[LANES.index(c)] for c in dest_lanes}
        reads.setdefault(base, set()).update(lanes)
    return reads


def drop_position_only(instructions, outputs):
    """Liveness from the end: keeps an instruction when a lane it writes is read later, or when it
    writes a mapped output register (o0, SV_Position, is never mapped)."""
    live = {}
    kept = []
    for line in reversed(instructions):
        written = registers_written(line)
        if written is None:
            kept.append(line)
            continue
        reg, lanes = written
        needed = (reg in outputs) if reg.startswith('o') else bool(lanes & live.get(reg, set()))
        if not needed:
            continue
        if reg.startswith('r'):
            live[reg] = live.get(reg, set()) - lanes
        for r, ls in registers_read(line).items():
            live.setdefault(r, set()).update(ls)
        kept.append(line)
    return list(reversed(kept))


def parse_map(text):
    return dict(item.split('=') for item in text.split(',')) if text else {}


def by_index(registers):
    return sorted(registers, key=lambda r: int(r[1:]))


def main():
    asm_path, binding_text = sys.argv[1], sys.argv[2]
    options = sys.argv[3:]
    inputs_text = outputs_text = ''
    for i in range(0, len(options), 2):
        if options[i] == '--inputs':
            inputs_text = options[i + 1]
        elif options[i] == '--outputs':
            outputs_text = options[i + 1]
        else:
            raise SystemExit(f'unknown option {options[i]}')
    bindings = parse_map(binding_text)
    inputs = parse_map(inputs_text)
    outputs = parse_map(outputs_text)
    lines = open(asm_path, encoding='utf-8').read().splitlines()
    temps = 0
    stage = None
    instructions = []
    for raw in lines:
        s = raw.strip()
        if s.startswith('ps_4_0') or s.startswith('vs_4_0'):
            stage = s[:2]
            continue
        if stage is None or not s or s.startswith('//'):
            continue
        if s.startswith('dcl_temps'):
            temps = int(s.split()[1])
            continue
        if s.startswith('dcl_'):
            continue
        instructions.append(s)
    out = []
    if stage == 'ps':
        t = Transcriber(bindings)
        body = [(t.translate(s), s) for s in instructions]
        if not inputs:
            inputs = {'v0': 'Color', 'v1': 'UV'}
        for reg in by_index(inputs):
            field = inputs[reg]
            out.append(f'    float4 {reg} = float4(input.UV, 0.0f, 0.0f);' if field == 'UV'
                       else f'    float4 {reg} = input.{field};')
        if temps:
            # precise: the compiler may not reassociate or fuse differently from the retail stream.
            out.append('    precise float4 ' + ', '.join(f'r{i} = 0.0f' for i in range(temps)) + ';')
        out.append('    precise float4 o0 = 0.0f;')
    else:
        if not outputs:
            raise SystemExit('a vertex shader transcription needs --outputs (its customized UVs)')
        kept = drop_position_only(instructions, outputs)
        assign = ' '.join(f'output.{outputs[r]} = {r};' for r in by_index(outputs))
        t = Transcriber(bindings, ret=assign)
        body = [(t.translate(s), s) for s in kept]
        for reg in by_index(inputs):
            field = inputs[reg]
            out.append(f'    float4 {reg} = float4(vertex.UV, 0.0f, 0.0f);' if field == 'UV'
                       else f'    float4 {reg} = vertex.{field};')
        used = sorted({int(r) for _, asm in body for r in re.findall(r'\br(\d+)\b', asm)})
        if used:
            out.append('    precise float4 ' + ', '.join(f'r{i} = 0.0f' for i in used) + ';')
        out.append('    precise float4 ' + ', '.join(f'{r} = 0.0f' for r in by_index(outputs)) + ';')
    width = max(len(h) for h, asm in body if asm != 'ret')
    for hlsl, asm in body:
        out.append(f'    {hlsl.ljust(width)} // {asm}')
    print('\n'.join(out))


if __name__ == '__main__':
    main()
