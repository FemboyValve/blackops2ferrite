"""Retail differential for the pose evaluation of the XAnim runtime (Plugins/T6Content/Source/T6Content/Content/T6XAnimCalc.cs), computed by
running the real t6mp.exe client routines in unicorn. Writes Data/xanim_calc.json.gz.

  DObjCalcAnim                     0x00449710(DObj*, partBits[5])
    -> XAnimCalc                   0x008e3ae0(DObj*, XAnimInfo*, weightScale, bClear, bNormQuat, XAnimCalcAnimInfo*, bufferIndex, DObjAnimMat*)
       -> XAnimClearRotTransArray  0x008e0760, XAnimCalcLeafInternal 0x008e3a20
          -> XAnimCalcParts<uchar> 0x008e1f80, XAnimCalcParts<ushort> 0x008e2bb0, XAnimCalcNonLoopEnd 0x008e07e0
             -> XAnim_GetTimeIndex 0x008dfd60 / 0x008dfe70
       -> XAnimNormalizeRotScaleTransArray 0x008e1560, XAnimMadRotTransArray 0x008e1b40, XAnimScaleRotTransArray 0x008e1220,
          XAnimApplyAdditives 0x008e1d30

The tree a pose is taken from is built and advanced by the client's own setters and update (the tree_oracle.py harness, whose docstring
lists every hook), over XAnimParts whose packed channels the harness generates: every one of the nine channel categories (no rotation,
keyed and constant 2- and 4-component quaternions, keyed byte and ushort translations, constant and absent translations), byte key tables
(numframes < 256), ushort key tables inline (fewer than 64 keys) and coarse + external (64 keys or more), numframes 0, the end frame
(time 1), the "jumpcut" notetrack (scr_const.jumpcut, t6mp 0x024e57a6, set to the harness's string), clips with bLeftHandGripIK, animated
bones the object lacks, and a DObj of two models. g_keepXYZ (0x02a0fe20, the XYZ lane mask the translation decode uses) has no static
value: the harness runs the client's own dynamic initializer for it (0x00b4f7a0), as the CRT does at startup. The channel bytes are the client's input, not its output: both sides decode the same
streams, so the corpus proves the decode, the blend and the additive arithmetic bit for bit; it says nothing about how a real asset is
laid out (Data/xanim_calc_real.json.gz, written by the port's own zone dump, is the real-clip corpus).

Compared per pose: the DObjAnimMat of every bone (8 floats by their bits; the buffer starts from a known pattern, so a bone the client
leaves alone is checked too), DObj.flags (the left-hand IK bit) and the skeleton's anim part bits.
"""
import gzip
import json
import math
import os
import random
import struct
import sys

from tree_oracle import (World, ComError, f32, fb, gen_entries, gen_ops, MODEL_BONES, NOTE_NAMES, NOTIFY_NAMES)

HERE = os.path.dirname(os.path.abspath(__file__))
DOBJ_CALC_ANIM = 0x00449710
SCR_CONST_JUMPCUT = 0x024e57a6
INIT_KEEP_XYZ = 0x00b4f7a0
EXTRA_MODEL_BONES = 2
TOTAL_BONES = MODEL_BONES + EXTRA_MODEL_BONES
JUMPCUT = NOTE_NAMES.index('jumpcut')


def unit_quat(rng, n):
    while True:
        v = [rng.gauss(0, 1) for _ in range(n)]
        norm = math.sqrt(sum(x * x for x in v))
        if norm > 1e-3:
            return [max(-32767, min(32767, int(round(x / norm * 32767)))) for x in v]


def quat_shorts(rng, n):
    if rng.random() < 0.1:
        return [rng.randint(-32768, 32767) for _ in range(n)]
    return unit_quat(rng, n)


def gen_channels(rng, bone_count):
    """The packed channels of one XAnimParts with `bone_count` animated bones."""
    wide = rng.random() < 0.3
    if wide:
        numframes = rng.choice([256, 257, 300, rng.randint(256, 700), 1000])
    else:
        numframes = rng.choice([0, 1, 2, 3, rng.randint(1, 60), rng.randint(1, 255), 255])
    keyed_ok = numframes >= 1
    rot = []
    for _ in range(bone_count):
        rot.append(rng.choice([0, 1, 2, 3, 4]) if keyed_ok else rng.choice([0, 3, 4]))
    rot.sort()
    trans_cat = [rng.choice([5, 6, 7, 8]) if keyed_ok else rng.choice([7, 8]) for _ in range(bone_count)]
    counts = [0] * 10
    for c in rot:
        counts[c] += 1
    for c in trans_cat:
        counts[c] += 1
    counts[9] = bone_count
    data_byte, data_short, data_float, random_short, random_byte, indices = [], [], [], [], [], []

    def keys():
        if numframes == 1:
            size = 1
        else:
            limit = numframes if rng.random() < 0.15 else min(numframes, rng.choice([1, 2, 3, 8, 30, 63, 64, 65, 120, 256, 257, 400]))
            size = rng.randint(1, max(1, limit))
        table = [0] + sorted(rng.sample(range(1, numframes), size - 1)) + [numframes]
        data_short.append(size)
        if not wide:
            data_byte.extend(table)
        elif size < 64:
            data_short.extend(table)
        else:
            coarse = ((size - 1) >> 8) + 1
            data_short.extend([table[j * 256] for j in range(coarse)] + [table[size]])
            indices.extend(table)
        return size

    for c in rot:
        if c in (1, 2):
            size = keys()
            stride = 4 if c == 2 else 2
            for _ in range(size + 1):
                random_short.extend(quat_shorts(rng, stride))
        elif c in (3, 4):
            data_short.extend([v & 0xffff for v in quat_shorts(rng, 4 if c == 4 else 2)])
    order = [(c, part) for part, c in enumerate(trans_cat)]
    rng.shuffle(order)
    order.sort(key=lambda item: item[0])
    for c, part in order:
        data_byte.append(part)
        if c in (5, 6):
            size = keys()
            mins = [f32(rng.uniform(-40.0, 40.0)) for _ in range(3)]
            scale = [f32(rng.choice([0.0, rng.uniform(0.0, 0.5), rng.uniform(0.0, 0.01)])) for _ in range(3)]
            data_float.extend([fb(v) for v in mins + scale])
            for _ in range(size + 1):
                if c == 5:
                    random_byte.extend(rng.randint(0, 255) for _ in range(3))
                else:
                    random_short.extend(struct.unpack('<h', struct.pack('<H', rng.randint(0, 65535)))[0] for _ in range(3))
        elif c == 7:
            data_float.extend(fb(f32(rng.uniform(-60.0, 60.0))) for _ in range(3))
    return {'numframes': numframes, 'counts': counts, 'data_byte': data_byte, 'data_short': data_short, 'data_float': data_float,
            'random_short': random_short, 'random_byte': random_byte, 'indices': indices, 'ik': rng.random() < 0.1}


class CalcWorld(World):
    """The tree harness with real channel data in every XAnimParts, a second model on every DObj and the pose call."""

    def __init__(self, spec):
        super().__init__(spec)
        t = self.t
        t.write(SCR_CONST_JUMPCUT, struct.pack('<H', self.note_ids[JUMPCUT]))
        t.call(INIT_KEEP_XYZ)
        first = t.r32(self.models)
        quats = spec['model_quats']
        roots = spec['model_roots']
        counts = [MODEL_BONES, EXTRA_MODEL_BONES]
        second = t.alloc(32)
        names = t.alloc(16)
        t.write(names, struct.pack('<%dH' % EXTRA_MODEL_BONES, *[0x300 + (MODEL_BONES + i) * 7 for i in range(EXTRA_MODEL_BONES)]))
        t.write(second + 4, bytes([EXTRA_MODEL_BONES]))
        t.w32(second + 8, names)
        models = t.alloc(16)
        t.w32(models, first)
        t.w32(models + 4, second)
        for k, model in enumerate((first, second)):
            t.write(model + 5, bytes([roots[k]]))
            q = t.alloc(8 * counts[k] + 16)
            flat = [v for bone in quats[k] for v in bone]
            t.write(q, struct.pack('<%dh' % len(flat), *flat))
            t.w32(model + 0x10, q)
        self.mats = []
        for dobj in self.dobjs:
            t.write(dobj + 9, bytes([2]))
            t.write(dobj + 0xa, bytes([TOTAL_BONES]))
            t.w32(dobj + 0x78, models)
            mat = t.alloc(32 * TOTAL_BONES + 32, 16)
            t.w32(dobj + 0x54, mat)
            self.mats.append(mat)

    def make_parts(self, name, entry):
        t = self.t
        p = super().make_parts(name, entry)
        ch = entry['channels']
        t.write(p + 0xe, struct.pack('<H', ch['numframes']))
        t.write(p + 0x13, bytes([1 if ch['ik'] else 0]))
        t.write(p + 0x18, bytes(ch['counts']))

        def stream(fmt, values, pad):
            a = t.alloc(struct.calcsize('<%d%s' % (len(values), fmt)) + pad + 16)
            t.write(a, struct.pack('<%d%s' % (len(values), fmt), *values))
            return a
        t.w32(p + 0x44, stream('B', ch['data_byte'], 8))
        t.w32(p + 0x48, stream('H', ch['data_short'], 8))
        t.w32(p + 0x4c, stream('I', ch['data_float'], 16))
        t.w32(p + 0x50, stream('h', ch['random_short'], 16))
        t.w32(p + 0x54, stream('B', ch['random_byte'], 8))
        t.w32(p + 0x5c, stream('H', ch['indices'], 8))
        return p

    def pose(self, tree, part_bits, keep_skel):
        """DObjCalcAnim into a buffer that starts from a known pattern (bone b, float f: 1000 * b + f)."""
        t = self.t
        dobj, mat = self.dobjs[tree], self.mats[tree]
        t.wf(mat, *[1000.0 * (i // 8) + (i % 8) for i in range(8 * TOTAL_BONES)])
        if not keep_skel:
            t.write(dobj + 0x14, bytes(20))
        bits = t.alloc(20)
        t.write(bits, struct.pack('<5I', *part_bits))
        t.call(DOBJ_CALC_ANIM, [dobj, bits], limit=50_000_000)
        return {'mat': t.rbits(mat, 8 * TOTAL_BONES), 'flags': t.read(dobj + 0x71, 1)[0],
                'skel': list(struct.unpack('<5I', t.read(dobj + 0x14, 20)))}


def run_case(rng, mode):
    entries = gen_entries(rng, None, mode)
    for entry in entries:
        if entry['kind'] == 'leaf':
            entry['channels'] = gen_channels(rng, len(entry['bones']))
            if rng.random() < 0.25 and entry['channels']['numframes'] > 1:
                # a jumpcut notetrack somewhere in the clip, kept in time order in front of "end"
                entry['notes'] = sorted(entry['notes'][:-1] + [[JUMPCUT, fb(f32(rng.uniform(0.0, 1.0)))]], key=lambda n: struct.unpack('<f', struct.pack('<I', n[1]))[0]) + [entry['notes'][-1]]
    trees = 2 if rng.random() < 0.25 else 1
    roots = [rng.randint(1, 3), rng.randint(0, 2)]
    spec = {'entries': entries, 'entnums': [5] + ([0] if trees > 1 else []), 'model_roots': roots,
            'model_quats': [[unit_quat(rng, 4) for _ in range(MODEL_BONES)], [unit_quat(rng, 4) for _ in range(EXTRA_MODEL_BONES)]]}
    case = {'spec': spec, 'steps': []}
    world = CalcWorld(spec)
    full = [0xffffffff] * 5
    for op in gen_ops(rng, entries, trees, 'calc'):
        step = {'op': op}
        try:
            world.apply(op)
        except ComError as e:
            raise RuntimeError('unexpected client error ' + str(e))
        poses = []
        for tree in range(trees):
            roll = rng.random()
            if roll < 0.75:
                bits, keep = full, False
            elif roll < 0.9:
                bits, keep = [rng.getrandbits(32) for _ in range(5)], False
            else:
                bits, keep = [rng.getrandbits(32) for _ in range(5)], True
            pose = world.pose(tree, bits, keep)
            pose.update({'tree': tree, 'bits': bits, 'keep': keep})
            poses.append(pose)
        step['poses'] = poses
        case['steps'].append(step)
    assert world.crit_depth == 0
    world.close()
    return case


def main():
    rng = random.Random(0x63616c63)
    count = int(os.environ.get('XANIM_CALC_CASES', '200'))
    cases = []
    for k in range(count):
        cases.append(run_case(rng, ['calc', 'calc', 'sync'][k % 3]))
        if k % 25 == 24:
            print(k + 1, 'cases', file=sys.stderr)
    path = os.environ.get('XANIM_CALC_OUT') or os.path.join(HERE, 'Data', 'xanim_calc.json.gz')
    with gzip.open(path, 'wt') as f:
        json.dump({'note_names': NOTE_NAMES, 'notify_names': NOTIFY_NAMES, 'model_bones': [MODEL_BONES, EXTRA_MODEL_BONES], 'cases': cases}, f,
                  separators=(',', ':'))
    leaves = [e for c in cases for e in c['spec']['entries'] if e['kind'] == 'leaf']
    print(path, len(cases), 'cases', sum(len(c['steps']) for c in cases), 'steps', sum(len(s['poses']) for c in cases for s in c['steps']), 'poses')
    print('  clips:', len(leaves), 'wide:', sum(1 for e in leaves if e['channels']['numframes'] > 255), 'numframes 0:',
          sum(1 for e in leaves if e['channels']['numframes'] == 0), 'external index tables:', sum(1 for e in leaves if e['channels']['indices']),
          'left hand ik:', sum(1 for e in leaves if e['channels']['ik']), 'jumpcut:', sum(1 for e in leaves if any(n[0] == JUMPCUT for n in e['notes'])))
    print('  bones per category:', [sum(e['channels']['counts'][i] for e in leaves) for i in range(10)])


if __name__ == '__main__':
    main()
