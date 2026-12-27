"""Retail differential vectors for the viewmodel XAnim tree's per-frame update (Source/BlackOps2CSharp/T6XAnimViewTree.cs),
computed by running the isolated t6mp.exe client routines in unicorn (t6mp_image.py, copied from ../ViewOracle). Writes
Data/xanim.json.gz. The routines run are exactly the two calls DObjUpdateClientInfo (t6mp 0x0043a6c0) makes on the tree:

  XAnimUpdateOldTime               0x008ded00(tree*, children, &parentState{0}, dtime, 1, &advancing)
  XAnimUpdateTimeAndNotetrack      0x008dea30(tree*, children, dtime, 3)   (flags 3: the viewmodel call 0x0041d0a9 pushes 3)
    -> 0x008dce30 CheckFree, 0x008de810 the leaf time update (frequency +0x34, bLoop +0x10, loopEntryTime +0x3c of XAnimParts)

over the retail global XAnimInfo array (0x02b6ee40, 64-byte nodes) with randomized trees: weights, goal times, rates, times, cycle
counts, cloned leaves (one animIndex twice), loop / non-loop animations with arbitrary frequency and loopEntryTime. The only
substitution is XAnimFreeInfo (0x008dcce0): it is the allocator's release (locks, pool bookkeeping the harness has not), so it is
replaced by its list unlink (children first, prev/next/parent/tree->children) and the freed indices are recorded; the two notetrack
scans of the leaf update (0x008dd920 / 0x008dd0f0, flags 1 / 2) are no-ops (notify delivery is not ported). Floats are
recorded as IEEE bit patterns.
"""
import gzip
import json
import os
import random
import struct

from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP

from t6mp_image import T6mpImage

HERE = os.path.dirname(os.path.abspath(__file__))
NODES = 0x02b6ee40
UPDATE_OLD_TIME, UPDATE_TIME, FREE_INFO = 0x008ded00, 0x008dea30, 0x008dcce0
# The notetrack scans the leaf update runs when the flags carry bits 1 / 2 (0x008dd920 / 0x008dd0f0): notify delivery is not ported.
NOTIFY_SCANS = (0x008dd920, 0x008dd0f0)
# XAnimInfo: notifyChild, notifyIndex, notifyName, notifyType, prev, next, children, parent, animIndex, animToModel, parts*,
# then XAnimState: currentAnimTime, oldTime, cycleCount, oldCycleCount, goalTime, goalWeight, weight, rate, instantWeightChange.
NODE = '<hhHHHHHHHHIIIhhIIIIB'


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def fb(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


class Oracle:
    def __init__(self):
        self.t = T6mpImage()
        self.freed = []
        self.t.uc.hook_add(UC_HOOK_CODE, self.on_free, begin=FREE_INFO, end=FREE_INFO)
        for scan in NOTIFY_SCANS:
            self.t.uc.hook_add(UC_HOOK_CODE, self.on_return, begin=scan, end=scan)

    def n(self, i):
        return NODES + 64 * i

    def r16(self, a):
        return struct.unpack('<H', self.t.read(a, 2))[0]

    def w16(self, a, v):
        self.t.write(a, struct.pack('<H', v & 0xffff))

    def on_free(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret, tree, idx = struct.unpack('<III', self.t.read(esp, 12))
        self.free(tree, idx)
        uc.reg_write(UC_X86_REG_EIP, ret)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)

    def on_return(self, uc, address, size, user):
        # cdecl no-op: the caller pops the arguments.
        esp = uc.reg_read(UC_X86_REG_ESP)
        uc.reg_write(UC_X86_REG_EIP, struct.unpack('<I', self.t.read(esp, 4))[0])
        uc.reg_write(UC_X86_REG_ESP, esp + 4)

    def free(self, tree, idx):
        a = self.n(idx)
        while self.r16(a + 0xc) != 0:
            self.free(tree, self.r16(a + 0xc))
        prev, nxt, parent = self.r16(a + 8), self.r16(a + 0xa), self.r16(a + 0xe)
        if prev == 0:
            if parent != 0:
                self.w16(self.n(parent) + 0xc, nxt)
            else:
                self.w16(tree + 4, nxt)
        else:
            self.w16(self.n(prev) + 0xa, nxt)
        if nxt != 0:
            self.w16(self.n(nxt) + 8, prev)
        self.freed.append(idx)

    def build(self, spec):
        """spec: {'root': state, 'leaves': [state + anim / freq / loop / entry]}; returns the tree holder (an XAnimTree_s**)."""
        t = self.t
        t.reset_heap()
        t.write(NODES, bytes(64 * 64))
        tree = t.alloc(16)
        holder = t.alloc(16)
        t.w32(holder, tree)
        count = len(spec['leaves'])
        root = 1
        self.w16(tree + 4, root)
        self.node(root, spec['root'], anim=0, a2m=0, ptr=0, prev=0, nxt=0, children=2 if count else 0, parent=0)
        for k, leaf in enumerate(spec['leaves']):
            parts = t.alloc(0x80)
            t.write(parts + 0x10, bytes([1 if leaf['loop'] else 0]))
            t.w32(parts + 0x34, leaf['freq'])
            t.w32(parts + 0x3c, leaf['entry'])
            i = 2 + k
            self.node(i, leaf, anim=leaf['anim'], a2m=1, ptr=parts, prev=i - 1 if k else 0,
                      nxt=i + 1 if k + 1 < count else 0, children=0, parent=root)
        self.freed = []
        return holder

    def node(self, i, s, anim, a2m, ptr, prev, nxt, children, parent):
        self.t.write(self.n(i), struct.pack(NODE, 0, -1, 0, 0, prev, nxt, children, parent, anim, a2m, ptr,
                                           s['cur'], s['old'], s['cycle'], s['ocycle'], s['gt'], s['gw'], s['w'], s['rate'],
                                           1 if s['inst'] else 0))

    def read_node(self, i):
        raw = self.t.read(self.n(i), struct.calcsize(NODE))
        (nc, ni, nn, nt, prev, nxt, children, parent, anim, a2m, ptr, cur, old, cycle, ocycle, gt, gw, w, rate,
         inst) = struct.unpack(NODE, raw)
        return {'anim': anim, 'cur': cur, 'old': old, 'cycle': cycle, 'ocycle': ocycle, 'gt': gt, 'gw': gw, 'w': w,
                'rate': rate, 'inst': inst}

    def snapshot(self, holder):
        tree = struct.unpack('<I', self.t.read(holder, 4))[0]
        root = self.r16(tree + 4)
        out = {'root': None, 'leaves': []}
        if root == 0:
            return out
        out['root'] = self.read_node(root)
        i = self.r16(self.n(root) + 0xc)
        while i:
            out['leaves'].append(self.read_node(i))
            i = self.r16(self.n(i) + 0xa)
        return out

    def update(self, holder, dtime_bits):
        """DObjUpdateClientInfo (t6mp 0x0043a6c0) past its lock: the two calls on the tree."""
        t = self.t
        tree = struct.unpack('<I', t.read(holder, 4))[0]
        children = self.r16(tree + 4)
        if children == 0:
            return
        parent = t.alloc(0x20)
        scratch = t.alloc(0x10)
        t.call(UPDATE_OLD_TIME, [holder, children, parent, dtime_bits, 1, scratch])
        children = self.r16(tree + 4)
        if children:
            t.call(UPDATE_TIME, [holder, children, dtime_bits, 3])


def rand_state(rng):
    weight = rng.choice([0.0, 1.0, rng.uniform(0.0, 1.0), rng.uniform(0.0, 1.0), 1e-6, 0.001])
    goal_weight = rng.choice([0.0, 1.0, weight, rng.uniform(0.0, 1.0)])
    goal_time = rng.choice([0.0, 0.0, rng.uniform(0.0, 0.5), rng.uniform(0.0, 2.0), 0.001])
    cur = rng.choice([0.0, rng.uniform(0.0, 1.0), rng.uniform(0.0, 1.0), 1.0, 0.99999988])
    cycle = rng.choice([0, 0, 0, 1, 2])
    rate = rng.choice([1.0, 1.0, rng.uniform(0.2, 2.5), 0.0])
    old = rng.choice([cur, cur, rng.uniform(0.0, 1.0)])
    old_cycle = rng.choice([cycle, cycle, cycle, max(0, cycle - 1)])
    return {'cur': fb(f32(cur)), 'old': fb(f32(old)), 'cycle': cycle, 'ocycle': old_cycle, 'gt': fb(f32(goal_time)),
            'gw': fb(f32(goal_weight)), 'w': fb(f32(weight)), 'rate': fb(f32(rate)), 'inst': rng.random() < 0.2}


def generate(rng, oracle, count_cases):
    cases = []
    for _ in range(count_cases):
        count = rng.randint(1, 8)
        anims = sorted(rng.sample(range(1, 0x58), count))
        if count > 1 and rng.random() < 0.3:
            anims.insert(rng.randrange(len(anims)), rng.choice(anims))
            anims.sort()
        leaves = []
        shared = {}
        for anim in anims:
            if anim in shared:
                # a restart's clone is a second instance of the same XAnimParts
                leaf = rand_state(rng)
                leaf.update(shared[anim])
                leaves.append(leaf)
                continue
            length = rng.choice([0.0, rng.uniform(0.05, 0.5), rng.uniform(0.3, 4.0), rng.uniform(1.0, 8.0)])
            freq = f32(1.0 / length) if length > 0 else rng.choice([0.0, f32(rng.uniform(0.0, 20.0))])
            if rng.random() < 0.15:
                freq = f32(rng.uniform(0.0, 20.0))
            entry = f32(rng.choice([0.0, rng.uniform(0.0, 0.95)]))
            leaf = rand_state(rng)
            leaf.update({'anim': anim, 'freq': fb(freq), 'loop': rng.random() < 0.35, 'entry': fb(entry)})
            shared[anim] = {k: leaf[k] for k in ('anim', 'freq', 'loop', 'entry')}
            leaves.append(leaf)
        root = rand_state(rng)
        if rng.random() < 0.85:
            root.update({'w': fb(1.0), 'gw': fb(1.0), 'gt': 0, 'rate': fb(1.0)})
        spec = {'root': root, 'leaves': leaves}
        holder = oracle.build(spec)
        steps = []
        for _ in range(rng.randint(1, 40)):
            ms = rng.choice([1, 8, 16, 16, 17, 33, 50, 100, rng.randint(1, 250)])
            dtime = f32(f32(float(ms)) * f32(0.001))
            oracle.freed = []
            oracle.update(holder, fb(dtime))
            steps.append({'ms': ms, 'dtime': fb(dtime), 'freed': list(oracle.freed), 'after': oracle.snapshot(holder)})
        cases.append({'tree': spec, 'steps': steps})
    return cases


def main():
    oracle = Oracle()
    rng = random.Random(0x78616e)
    cases = generate(rng, oracle, int(os.environ.get('XANIM_CASES', '600')))
    path = os.path.join(HERE, 'Data', 'xanim.json.gz')
    with gzip.open(path, 'wt') as f:
        json.dump({'cases': cases}, f, separators=(',', ':'))
    print(path, len(cases), 'cases', sum(len(c['steps']) for c in cases), 'steps')


if __name__ == '__main__':
    main()
