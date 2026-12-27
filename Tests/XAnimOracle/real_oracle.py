"""Retail differential for the pose evaluation on REAL clips: Data/xanim_real_clips.json.gz holds XAnimParts of the retail install as
the port's zone adapter reads them (T6XAnimZoneParts, written by XAnimRealDump / real_dump.sh: header values, the six channel streams,
bone names, notetracks). Each clip is written into the client's memory as an XAnimParts, played as the one leaf of a tree on an object
whose model has the clip's bones (shuffled, a few dropped, a few foreign ones added), and the client's own DObjCalcAnim (t6mp 0x00449710,
see calc_oracle.py for the routines below it) is asked for the pose, and for a delta clip its XAnimGetAbsDelta (0x00620410, see
delta_oracle.py) for the root motion, at a spread of times: 0, 1, the first and last frame boundaries,
random times, and the frame in front of every notetrack. Writes Data/xanim_real.json.gz.

The harness is tree_oracle.py's (its docstring lists every hook) with calc_oracle.py's two additions (scr_const.jumpcut, the g_keepXYZ
initializer). What the corpus proves: on real channel and delta layouts (key tables, coarse + external tables, the value distributions of
shipped clips) the port's decode gives the client's bits, and the adapter's slices are long enough for everything the decode reads. What
it does not prove by itself: that the adapter pairs the right pointer with the right count. Both sides decode the dump, so a consistent
misreading would agree; that pairing is the retail loader's own (Load_XAnimParts, which the adapter cites).
"""
import gzip
import json
import os
import random
import struct
import sys

from tree_oracle import World, f32, fb
from calc_oracle import DOBJ_CALC_ANIM, SCR_CONST_JUMPCUT, INIT_KEEP_XYZ, unit_quat
from delta_oracle import write_delta, GET_ABS_DELTA

HERE = os.path.dirname(os.path.abspath(__file__))
SET_GOAL_WEIGHT, SET_TIME = 0x005e27c0, 0x00464bc0
NO_CMD = 0xffffffff


def bits_to_float(v):
    return struct.unpack('<f', struct.pack('<I', v))[0]


class RealWorld(World):
    """One real clip as the leaf (animation 1) of a root blend; the object's model is given by the case."""

    def __init__(self, clip, model):
        self.clip = clip
        self.model = model
        self.bone_ids = {}
        self.note_strings = {}
        spec = {'entries': [{'kind': 'blend', 'children': 1, 'num': 1, 'flags': 0},
                            {'kind': 'leaf', 'loop': clip['loop'], 'freq': clip['freq'], 'entry': clip['entry'], 'bones': [], 'notes': [], 'default': False}],
                'entnums': [0]}
        super().__init__(spec)
        t = self.t
        t.call(INIT_KEEP_XYZ)
        names = model['bones']
        m = t.alloc(32)
        t.write(m + 4, bytes([len(names), model['roots']]))
        name_array = t.alloc(2 * len(names) + 8)
        t.write(name_array, struct.pack('<%dH' % len(names), *[self.bone_id(n) for n in names]))
        t.w32(m + 8, name_array)
        q = t.alloc(8 * len(names) + 16)
        flat = [v for bone in model['quats'] for v in bone]
        t.write(q, struct.pack('<%dh' % len(flat), *flat))
        t.w32(m + 0x10, q)
        models = t.alloc(16)
        t.w32(models, m)
        dobj = self.dobjs[0]
        t.write(dobj + 9, bytes([1, len(names)]))
        t.w32(dobj + 0x78, models)
        self.mat = t.alloc(32 * len(names) + 32, 16)
        t.w32(dobj + 0x54, self.mat)
        self.bone_count = len(names)
        t.call(SET_GOAL_WEIGHT, [dobj, 0, fb(1.0), 0, fb(1.0), 0, 0, 0, NO_CMD])
        t.call(SET_GOAL_WEIGHT, [dobj, 1, fb(1.0), 0, fb(1.0), 0, 0, 0, NO_CMD])

    def bone_id(self, name):
        """A script-string id per distinct bone name (the client compares bone names by id only)."""
        if name not in self.bone_ids:
            self.bone_ids[name] = 0x300 + len(self.bone_ids) * 7
        return self.bone_ids[name]

    def note_id(self, name):
        if name == 'end':
            return self.note_ids[0]
        if name not in self.note_strings:
            self.note_strings[name] = self.sl_string(name)
            if name == 'jumpcut':
                self.t.write(SCR_CONST_JUMPCUT, struct.pack('<H', self.note_strings[name]))
        return self.note_strings[name]

    def make_parts(self, name, entry):
        t = self.t
        c = self.clip
        p = t.alloc(0x80)
        t.w32(p, self.cstr(name))
        t.write(p + 0xe, struct.pack('<H', c['numframes']))
        t.write(p + 0x10, bytes([1 if c['loop'] else 0]))
        t.write(p + 0x13, bytes([1 if c['ik'] else 0]))
        t.write(p + 0x18, bytes(c['counts']))
        t.write(p + 0x22, bytes([len(c['notes'])]))
        t.w32(p + 0x34, c['freq'])
        t.w32(p + 0x3c, c['entry'])
        nb = t.alloc(2 * len(c['bones']) + 8)
        t.write(nb, struct.pack('<%dH' % len(c['bones']), *[self.bone_id(n) for n in c['bones']]))
        t.w32(p + 0x40, nb)
        notes = t.alloc(8 * len(c['notes']) + 8)
        for k, (note, time) in enumerate(c['notes']):
            t.write(notes + 8 * k, struct.pack('<HHI', self.note_id(note), 0, time))
        t.w32(p + 0x60, notes)

        def stream(fmt, values, pad):
            a = t.alloc(struct.calcsize('<%d%s' % (len(values), fmt)) + pad + 16)
            t.write(a, struct.pack('<%d%s' % (len(values), fmt), *values))
            return a
        t.w32(p + 0x44, stream('B', c['data_byte'], 8))
        t.w32(p + 0x48, stream('H', c['data_short'], 8))
        t.w32(p + 0x4c, stream('I', c['data_float'], 16))
        t.w32(p + 0x50, stream('h', c['random_short'], 16))
        t.w32(p + 0x54, stream('B', c['random_byte'], 8))
        t.w32(p + 0x5c, stream('H', c['indices'], 8))
        if c['delta'] is not None:
            write_delta(t, p, c['delta'])
        return p

    def abs_delta(self, time):
        """XAnimGetAbsDelta (t6mp 0x00620410) of the clip: its delta parts as the port's adapter read them from the zone."""
        t = self.t
        rot, trans = t.alloc(32), t.alloc(32)
        t.wf(rot, 777.0, 778.0, 779.0, 780.0)
        t.wf(trans, 777.0, 778.0, 779.0)
        t.call(GET_ABS_DELTA, [self.anims, 1, rot, trans, time])
        return {'time': time, 'rot': t.rbits(rot, 4), 'trans': t.rbits(trans, 3)}

    def pose(self, time):
        t = self.t
        dobj = self.dobjs[0]
        t.call(SET_TIME, [self.trees[0], 1, time])
        t.wf(self.mat, *[1000.0 * (i // 8) + (i % 8) for i in range(8 * self.bone_count)])
        t.write(dobj + 0x14, bytes(20))
        bits = t.alloc(20)
        t.write(bits, struct.pack('<5I', *([0xffffffff] * 5)))
        t.call(DOBJ_CALC_ANIM, [dobj, bits], limit=80_000_000)
        return {'time': time, 'mat': t.rbits(self.mat, 8 * self.bone_count), 'flags': t.read(dobj + 0x71, 1)[0]}


def make_model(rng, clip):
    bones = list(dict.fromkeys(clip['bones']))
    rng.shuffle(bones)
    drop = rng.choice([0, 0, 1, 2, 5]) if len(bones) > 3 else 0
    bones = bones[drop:]
    for k in range(rng.choice([0, 0, 1, 3])):
        bones.insert(rng.randrange(len(bones) + 1), 'port_extra_bone_%d' % k)
    bones = bones[:158]
    return {'bones': bones, 'roots': rng.randint(0, min(2, len(bones))), 'quats': [unit_quat(rng, 4) for _ in bones]}


def times_for(rng, clip):
    n = clip['numframes']
    times = [0.0, 1.0, 0.5]
    if n:
        times += [1.0 / n, (n - 1.0) / n, (n - 0.5) / n, 0.5 / n, 0.99999988]
        for name, time in clip['notes']:
            note = bits_to_float(time)
            frame = int(f32(note) * n) - 1
            if 0 <= frame < n:
                times += [(frame + 0.5) / n, frame / n]
    times += [rng.uniform(0.0, 1.0) for _ in range(6)]
    out = []
    for value in times:
        b = fb(f32(min(max(value, 0.0), 1.0)))
        if b not in out:
            out.append(b)
    return out[:16]


def main():
    rng = random.Random(0x7265616c)
    with gzip.open(os.path.join(HERE, 'Data', 'xanim_real_clips.json.gz'), 'rt') as f:
        source = json.load(f)
    cases = []
    for k, clip in enumerate(source['clips']):
        model = make_model(rng, clip)
        world = RealWorld(clip, model)
        times = times_for(rng, clip)
        poses = [world.pose(time) for time in times]
        deltas = [world.abs_delta(time) for time in times] if clip['delta'] is not None else []
        assert world.crit_depth == 0
        world.close()
        cases.append({'clip': k, 'name': clip['name'], 'model': model, 'poses': poses, 'deltas': deltas})
        if k % 20 == 19:
            print(k + 1, 'clips', file=sys.stderr)
    path = os.path.join(HERE, 'Data', 'xanim_real.json.gz')
    with gzip.open(path, 'wt') as f:
        json.dump({'cases': cases}, f, separators=(',', ':'))
    print(path, len(cases), 'clips', sum(len(c['poses']) for c in cases), 'poses',
          sum(len(c['model']['bones']) * len(c['poses']) for c in cases), 'bone poses', sum(len(c['deltas']) for c in cases), 'clip deltas of',
          sum(1 for c in cases if c['deltas']), 'delta clips')


if __name__ == '__main__':
    main()
