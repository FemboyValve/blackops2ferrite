"""Retail differential for the root-motion (delta) half of the XAnim runtime (Plugins/T6Content/Source/T6Content/Content/T6XAnimDelta.cs),
computed by running the real t6mp.exe client routines in unicorn. Writes Data/xanim_delta.json.gz.

  XAnimCalcDelta        0x00407d00(DObj*, animIndex, vec2 rot*, vec3 trans*, bUseGoalWeight)
  XAnimCalcAbsDelta     0x006103d0(DObj*, animIndex, vec4 rot*, vec3 trans*)
    -> XAnimCalcDeltaTree       0x008deef0 -> XAnimCalcAbsDeltaParts 0x008de5d0, XAnimCalcRelDeltaParts 0x008dca30
  XAnimGetAbsDelta      0x00620410(XAnim_s*, animIndex, vec4 rot*, vec3 trans*, time)
    -> XAnim_CalcDeltaForTime   0x00424ca0 (XAnim_CalcRotDeltaDuring 0x008dff80 / 0x008e0200, XAnim_CalcPosDeltaDuring 0x008e0080 /
       0x008e0300), XAnim_CalcDelta3DForTime 0x0051a180 (0x008e0480 / 0x008e05f0)

The trees are built and advanced by the client's own setters and update (the tree_oracle.py harness, whose docstring lists every hook,
plus the g_keepXYZ initializer 0x00b4f7a0 as in calc_oracle.py). Every leaf is an XAnimParts with generated delta parts: bDelta (a
2-component rotation track) or bDelta3D (a 4-component one) or neither, each track absent, constant (size 0) or keyed, the translation
track byte or ushort samples, key tables of bytes (numframes < 256) or ushorts, numframes 0, looping clips (the wrapped-loop span of
XAnimCalcRelDeltaParts). After every operation the client is asked for the relative delta below several animations (by weight and by goal
weight), the absolute delta of several animations in the tree, and once per case the absolute delta of every clip at a spread of times.
Every answer is compared by its float bits; the output buffers start from a known pattern.
"""
import gzip
import json
import os
import random
import struct
import sys

from tree_oracle import World, ComError, f32, fb, gen_entries, gen_ops, NOTE_NAMES, NOTIFY_NAMES
from calc_oracle import INIT_KEEP_XYZ

HERE = os.path.dirname(os.path.abspath(__file__))
CALC_DELTA, CALC_ABS_DELTA, GET_ABS_DELTA = 0x00407d00, 0x006103d0, 0x00620410


def gen_table(rng, numframes, size):
    return [0] + sorted(rng.sample(range(1, numframes), size - 1)) + [numframes]


def gen_delta(rng):
    """The delta parts of one clip: {'numframes', 'kind' (0 none, 1 bDelta, 2 bDelta3D), 'trans', 'quat2', 'quat'}."""
    wide = rng.random() < 0.3
    numframes = rng.choice([256, 300, rng.randint(256, 600)]) if wide else rng.choice([0, 1, 2, rng.randint(1, 60), rng.randint(1, 255), 255])

    def size():
        if numframes == 0:
            return 0
        if rng.random() < 0.3:
            return 0
        return rng.randint(1, min(numframes, rng.choice([1, 2, 5, 20, 80])))

    def trans():
        if rng.random() < 0.15:
            return None
        n = size()
        small = rng.random() < 0.5
        t = {'size': n, 'small': small}
        if n == 0:
            t['frame0'] = [fb(f32(rng.uniform(-200.0, 200.0))) for _ in range(3)]
        else:
            t['mins'] = [fb(f32(rng.uniform(-200.0, 200.0))) for _ in range(3)]
            t['scale'] = [fb(f32(rng.choice([0.0, rng.uniform(0.0, 2.0), rng.uniform(0.0, 0.01)]))) for _ in range(3)]
            t['frames'] = [rng.randint(0, 255 if small else 65535) for _ in range(3 * (n + 1))]
            t['indices'] = gen_table(rng, numframes, n)
        return t

    def quat(stride):
        if rng.random() < 0.2:
            return None
        n = size()
        q = {'size': n, 'frames': [rng.randint(-32767, 32767) for _ in range(stride * (n + 1))]}
        if rng.random() < 0.1:
            q['frames'] = [0] * len(q['frames'])
        if n:
            q['indices'] = gen_table(rng, numframes, n)
        return q

    return {'numframes': numframes, 'kind': rng.choice([0, 1, 1, 1, 2, 2]), 'trans': trans(), 'quat2': quat(2), 'quat': quat(4)}


def write_delta(t, p, d):
    """Writes the delta parts `d` (gen_delta's shape) behind the XAnimParts at `p`: numframes, bDelta / bDelta3D, deltaPart."""
    wide = d['numframes'] > 255
    t.write(p + 0xe, struct.pack('<H', d['numframes']))
    t.write(p + 0x11, bytes([1 if d['kind'] == 1 else 0, 1 if d['kind'] == 2 else 0]))

    def table(values):
        return struct.pack('<%d%s' % (len(values), 'H' if wide else 'B'), *values)

    part = t.alloc(16)
    tr = d['trans']
    if tr is not None:
        if tr['size'] == 0:
            a = t.alloc(0x20)
            t.write(a, struct.pack('<HBB3I', 0, 1 if tr['small'] else 0, 0, *tr['frame0']))
        else:
            index_bytes = table(tr['indices'])
            a = t.alloc(0x20 + len(index_bytes) + 16)
            frames = t.alloc(len(tr['frames']) * 2 + 16)
            t.write(frames, struct.pack('<%d%s' % (len(tr['frames']), 'B' if tr['small'] else 'H'), *tr['frames']))
            t.write(a, struct.pack('<HBB3I3II', tr['size'], 1 if tr['small'] else 0, 0, *tr['mins'], *tr['scale'], frames))
            t.write(a + 0x20, index_bytes)
        t.w32(part, a)
    for slot, key, stride in ((4, 'quat2', 2), (8, 'quat', 4)):
        q = d[key]
        if q is None:
            continue
        if q['size'] == 0:
            a = t.alloc(16)
            t.write(a, struct.pack('<HH%dh' % stride, 0, 0, *q['frames']))
        else:
            index_bytes = table(q['indices'])
            a = t.alloc(8 + len(index_bytes) + 16)
            frames = t.alloc(len(q['frames']) * 2 + 16)
            t.write(frames, struct.pack('<%dh' % len(q['frames']), *q['frames']))
            t.write(a, struct.pack('<HHI', q['size'], 0, frames))
            t.write(a + 8, index_bytes)
        t.w32(part + slot, a)
    t.w32(p + 0x64, part)


class DeltaWorld(World):
    def __init__(self, spec):
        super().__init__(spec)
        self.t.call(INIT_KEEP_XYZ)

    def make_parts(self, name, entry):
        p = super().make_parts(name, entry)
        write_delta(self.t, p, entry['delta'])
        return p

    def out(self, count):
        a = self.t.alloc(4 * count + 16)
        self.t.wf(a, *[777.0 + i for i in range(count)])
        return a

    def rel(self, tree, anim, use_goal):
        rot, trans = self.out(2), self.out(3)
        self.t.call(CALC_DELTA, [self.dobjs[tree], anim, rot, trans, 1 if use_goal else 0])
        return {'tree': tree, 'anim': anim, 'goal': use_goal, 'rot': self.t.rbits(rot, 2), 'trans': self.t.rbits(trans, 3)}

    def abs(self, tree, anim):
        rot, trans = self.out(4), self.out(3)
        self.t.call(CALC_ABS_DELTA, [self.dobjs[tree], anim, rot, trans])
        return {'tree': tree, 'anim': anim, 'rot': self.t.rbits(rot, 4), 'trans': self.t.rbits(trans, 3)}

    def clip(self, anim, time):
        rot, trans = self.out(4), self.out(3)
        self.t.call(GET_ABS_DELTA, [self.anims, anim, rot, trans, time])
        return {'anim': anim, 'time': time, 'rot': self.t.rbits(rot, 4), 'trans': self.t.rbits(trans, 3)}


def run_case(rng, mode):
    entries = gen_entries(rng, None, mode)
    for entry in entries:
        if entry['kind'] == 'leaf':
            entry['delta'] = gen_delta(rng)
    trees = 2 if rng.random() < 0.2 else 1
    spec = {'entries': entries, 'entnums': [5] + ([0] if trees > 1 else [])}
    world = DeltaWorld(spec)
    count = len(entries)
    blends = [i for i, e in enumerate(entries) if e['kind'] == 'blend']
    case = {'spec': spec, 'clips': [], 'steps': []}
    for anim in range(count):
        times = [0.0, 1.0, 0.5, 0.99999988] + [rng.uniform(0.0, 1.0) for _ in range(4)]
        frames = entries[anim]['delta']['numframes'] if entries[anim]['kind'] == 'leaf' else 0
        if frames:
            times += [1.0 / frames, (frames - 1.0) / frames, rng.randint(0, frames) / frames]
        for time in times:
            case['clips'].append(world.clip(anim, fb(f32(min(max(time, 0.0), 1.0)))))
    for op in gen_ops(rng, entries, trees, 'calc'):
        try:
            world.apply(op)
        except ComError as e:
            raise RuntimeError('unexpected client error ' + str(e))
        queries = {'rel': [], 'abs': []}
        for tree in range(trees):
            for anim in [0] + rng.sample(blends, min(len(blends), 2)) + [rng.randrange(count)]:
                queries['rel'].append(world.rel(tree, anim, rng.random() < 0.5))
            for anim in [0] + rng.sample(range(count), min(count, 3)):
                queries['abs'].append(world.abs(tree, anim))
        case['steps'].append({'op': op, 'queries': queries})
    assert world.crit_depth == 0
    world.close()
    return case


def main():
    rng = random.Random(0x64656c74)
    count = int(os.environ.get('XANIM_DELTA_CASES', '200'))
    cases = []
    for k in range(count):
        cases.append(run_case(rng, ['calc', 'sync', 'calc'][k % 3]))
        if k % 25 == 24:
            print(k + 1, 'cases', file=sys.stderr)
    path = os.environ.get('XANIM_DELTA_OUT') or os.path.join(HERE, 'Data', 'xanim_delta.json.gz')
    with gzip.open(path, 'wt') as f:
        json.dump({'note_names': NOTE_NAMES, 'notify_names': NOTIFY_NAMES, 'cases': cases}, f, separators=(',', ':'))
    leaves = [e['delta'] for c in cases for e in c['spec']['entries'] if e['kind'] == 'leaf']
    print(path, len(cases), 'cases', sum(len(c['steps']) for c in cases), 'steps',
          sum(len(s['queries']['rel']) for c in cases for s in c['steps']), 'relative,',
          sum(len(s['queries']['abs']) for c in cases for s in c['steps']), 'absolute,', sum(len(c['clips']) for c in cases), 'clip deltas')
    print('  clips:', len(leaves), 'bDelta:', sum(1 for d in leaves if d['kind'] == 1), 'bDelta3D:', sum(1 for d in leaves if d['kind'] == 2),
          'wide:', sum(1 for d in leaves if d['numframes'] > 255), 'keyed trans:', sum(1 for d in leaves if d['trans'] and d['trans']['size']),
          'keyed quat2:', sum(1 for d in leaves if d['quat2'] and d['quat2']['size']), 'keyed quat:', sum(1 for d in leaves if d['quat'] and d['quat']['size']))


if __name__ == '__main__':
    main()
