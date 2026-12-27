"""A line-for-line Python transcription of Source/BlackOps2CSharp/T6XAnimViewTree.cs (T6XAnimInfoPool + T6XAnimViewTree), replayed over the retail
corpora with the same comparison the C# tests make (every float by its IEEE bits). C# is not built in this worktree; this is the executable
check that the transcription of the port's semantics (including the accessors / tree free added with the lifecycle corpus) agrees with the client:

    python tree_port_mirror.py            # Data/xanim_setters.json.gz and Data/xanim_lifecycle.json.gz

It does NOT stand in for the C# tests (XAnimSetterOracleTests.cs, XAnimLifecycleOracleTests.cs): those replay the real class.
"""
import gzip
import json
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
CAPACITY = 0x1000
SLOT_COUNT = 0x58
DELTA_MIN = struct.unpack('<f', struct.pack('<f', 0.001))[0]
EXHAUSTED = '\u0015exceeded maximum number of anim info'


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def fb(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


def bf(b):
    return struct.unpack('<f', struct.pack('<I', b))[0]


class Exhausted(Exception):
    pass


class Info:
    def __init__(self, id_, anim, pool_index):
        self.id, self.anim, self.pool_index = id_, anim, pool_index
        self.cur = self.old = self.gt = self.gw = self.w = self.rate = 0.0
        self.cycle = self.ocycle = 0
        self.inst = False

    def copy_state_from(self, o):
        self.cur, self.old, self.cycle, self.ocycle = o.cur, o.old, o.cycle, o.ocycle
        self.gt, self.gw, self.w, self.rate, self.inst = o.gt, o.gw, o.w, o.rate, o.inst


class Pool:
    def __init__(self):
        self.next = [(k + 1) % CAPACITY for k in range(CAPACITY)]
        self.prev = [(k + CAPACITY - 1) % CAPACITY for k in range(CAPACITY)]
        self.live = [False] * CAPACITY
        self.live[0] = True
        self.string_references = 0

    def allocate(self):
        index = self.next[0]
        if index == 0:
            raise Exhausted(EXHAUSTED)
        self.next[0] = self.next[index]
        self.prev[self.next[0]] = 0
        self.live[index] = True
        return index

    def release(self, index):
        if index <= 0 or index >= CAPACITY or not self.live[index]:
            raise RuntimeError('XAnimInfo %d is not allocated' % index)
        self.live[index] = False
        self.next[index] = self.next[0]
        self.prev[index] = 0
        self.prev[self.next[0]] = index
        self.next[0] = index

    @property
    def free_count(self):
        count, i = 0, self.next[0]
        while i != 0:
            count += 1
            i = self.next[i]
        return count

    def next_free(self, depth):
        out, i = [], self.next[0]
        while i != 0 and len(out) < depth:
            out.append(i)
            i = self.next[i]
        return out


class Tree:
    def __init__(self, clips, pool):
        self.clips = clips          # slot -> (frequency, loop, loopEntryTime)
        self.pool = pool
        self.refs = [0] * SLOT_COUNT
        self.root = None
        self.leaves = []
        self.next_id = 1

    # ---- XAnimGetInfoIndex_r
    def get_info(self, anim):
        if self.root is None:
            return None
        if anim == 0:
            return self.root
        for leaf in self.leaves:
            if leaf.anim == anim:
                return leaf
        return None

    def has_finished(self, anim):
        info = self.get_info(anim)
        if info is None:
            return True
        t = info.cur
        if info.old <= t and t != 1.0 and info.cycle <= info.ocycle:
            return False
        return True

    def get_weight(self, anim):
        info = self.get_info(anim)
        return info.w if info else 0.0

    # XAnimGetTime 0x006be0e0
    def get_time(self, anim):
        info = self.get_info(anim)
        return info.cur if info else 0.0

    def set_time(self, anim, time):
        info = self.get_info(anim)
        if info is None:
            return
        info.cur = time
        info.old = time
        info.cycle = 0
        info.ocycle = 0

    # XAnimSetRate 0x0042f0b0
    def set_rate(self, anim, rate):
        info = self.get_info(anim)
        if info is not None:
            info.rate = rate

    # XAnimClearGoalWeight 0x0040aed0: the single info, forceBlendTime 0
    def clear_goal_weight(self, anim, blend):
        info = self.get_info(anim)
        if info is not None:
            self.clear_goal_weight_internal(info, blend, False)

    def alloc_leaf(self, anim, after):
        self.refs[anim] += 1
        self.pool.string_references += 1
        index = self.pool.allocate()
        info = Info(self.next_id, anim, index)
        self.next_id += 1
        at = 0
        while at < len(self.leaves) and (self.leaves[at].anim <= anim if after else self.leaves[at].anim < anim):
            at += 1
        self.leaves.insert(at, info)
        return info

    def alloc_info_index(self, anim):
        if anim == 0:
            index = self.pool.allocate()      # C#: the object initializer allocates before anything is assigned
            self.root = Info(self.next_id, 0, index)
            self.next_id += 1
            return self.root
        if self.root is None:
            index = self.pool.allocate()
            r = Info(self.next_id, 0, index)
            self.next_id += 1
            r.gw, r.w, r.gt, r.rate = 1.0, 1.0, 0.0, 1.0
            self.root = r
        return self.alloc_leaf(anim, False)

    def free_info(self, info):
        if info is self.root:
            for child in list(self.leaves):
                self.free_info(child)
            self.root = None
            self.pool.release(info.pool_index)
            return
        self.leaves.remove(info)
        self.refs[info.anim] -= 1
        self.pool.string_references -= 1
        self.pool.release(info.pool_index)

    # XAnimFreeTree 0x006e8910 (Free = 0)
    def free_tree(self):
        if self.root is not None:
            self.free_info(self.root)

    def check_free_info(self, info, p3):
        if info.w == 0.0:
            p3 = 0
        if info is self.root:
            for child in list(self.leaves):
                self.check_free_info(child, p3)
            if not self.leaves and p3 == 0 and info.gw == 0.0:
                self.free_info(info)
            return
        if p3 == 0 and info.gw == 0.0:
            self.free_info(info)

    @staticmethod
    def set_goal_weight_node(info, gw, gt, rate):
        if info.anim == 0:
            gw, gt, rate = 1.0, 0.0, 1.0
        if gt == 0.0:
            info.w = gw
            info.gt = 0.0
            info.inst = True
        else:
            if info.w == 0.0:
                info.w = f32(gw * DELTA_MIN)
            weight = info.w
            delta = f32(weight - gw)
            if delta == 0.0 or 0.0 < f32(f32(info.gw - gw) * delta):
                info.gt = gt
            else:
                cur = info.gt
                if f32(gt - cur) < 0.0:
                    cur = gt
                info.gt = cur
            if gw != 0.0:
                fraction = f32(delta / weight) if gw < weight else f32(f32(gw - weight) / gw)
                gt = f32(fraction * gt)
                cur = info.gt
                if f32(cur - gt) < 0.0:
                    cur = gt
                info.gt = cur
        info.gw = gw
        info.rate = rate

    @staticmethod
    def clear_goal_weight_internal(info, blend, force):
        if info.gw == 0.0 and not force:
            cur = info.gt
            if f32(blend - cur) < 0.0:
                cur = blend
            info.gt = cur
        else:
            info.gt = blend
        info.gw = 0.0
        if blend == 0.0:
            info.old = 0.0
            info.cur = 0.0
            info.cycle = 0
            info.ocycle = 0
            info.w = 0.0
            info.inst = True

    def clear_tree_goal_weights(self, anim, blend):
        info = self.get_info(anim)
        if info is None:
            return
        self.clear_goal_weight_internal(info, blend, True)
        if info is self.root:
            previous = 0
            for child in self.leaves:
                self.clear_goal_weight_internal(child, blend, previous != child.anim)
                previous = child.anim

    def clone_init_time(self, info):
        clone = self.alloc_leaf(info.anim, False)
        clone.copy_state_from(info)
        clone.cur = clone.old = 0.0
        clone.cycle = clone.ocycle = 0
        clone.w = 0.0
        clone.inst = True
        return clone

    def init_time(self, info, gt):
        if (info.cur != 0.0 or info.cycle != 0) and info.cycle == info.ocycle:
            if gt != 0.0 and info.w != 0.0:
                clone = self.clone_init_time(info)
                self.clear_goal_weight_internal(info, gt, True)
                return clone
            info.cycle = info.ocycle = 0
            info.cur = info.old = 0.0
        return info

    def restart(self, info, gt):
        return info if info.anim == 0 else self.init_time(info, gt)

    def set_goal_weight(self, anim, gw, gt, rate, restart):
        if gw < DELTA_MIN:
            gw = 0.0
        info = self.get_info(anim)
        if info is not None:
            if restart:
                info = self.restart(info, gt)
        else:
            if gw == 0.0:
                return False
            info = self.alloc_info_index(anim)
            info.cur = info.old = 0.0
            info.cycle = info.ocycle = 0
            info.gt = info.gw = info.w = info.rate = 0.0
            info.inst = False
        self.set_goal_weight_node(info, gw, gt, rate)
        return True

    # ---- DObjUpdateClientInfo
    def update_client_info(self, dtime):
        if self.root is None:
            return
        self.update_old_time(self.root, False, 0.0, 0, dtime, True, [False])
        if self.root is not None:
            self.update_time_and_notetrack(self.root, dtime)

    def update_old_time(self, info, is_leaf, ptime, pcycle, dtime, param5, advancing):
        if not param5 or info.gt <= dtime:
            info.w = info.gw
            info.gt = 0.0
            blending = param5 and info.gw != 0.0
        else:
            gt, gw = info.gt, info.gw
            weight = f32(f32(f32(f32(gw - info.w) * dtime) / gt) + info.w)
            info.w = weight
            if f32(1.0000001e-6) <= weight:
                info.gt = f32(gt - dtime)
                blending = param5
            else:
                info.w = f32(gw * DELTA_MIN)
                info.gt = f32(gt - dtime)
                blending = gw != 0.0
        info.inst = False
        child_advancing = [False]
        if not is_leaf:
            for child in list(self.leaves):
                self.update_old_time(child, True, ptime, pcycle, dtime, blending, child_advancing)
            ca = child_advancing[0]
        else:
            ca = self.clips[info.anim][0] != 0.0
        if not blending or not ca:
            if info.cur != ptime or info.cycle != pcycle:
                info.cur = ptime
                info.cycle = pcycle
        else:
            advancing[0] = True
        info.ocycle = info.cycle
        info.old = info.cur

    def update_time_and_notetrack(self, root, dtime):
        if root.w == 0.0:
            self.check_free_info(root, 0)
            return
        child_dtime = f32(root.rate * dtime)
        if child_dtime == 0.0:
            self.check_free_info(root, 1)
            return
        for child in list(self.leaves):
            if child.w == 0.0:
                self.check_free_info(child, 0)
                continue
            self.update_time_leaf(child, child_dtime)

    def update_time_leaf(self, info, dtime):
        freq, loop, entry = self.clips[info.anim]
        step = f32(f32(info.rate * freq) * dtime)
        if step == 0.0:
            return
        old = info.old
        cycle = info.cycle
        t = f32(old + step)
        new_cycle = cycle
        if 1.0 <= t:
            if not loop:
                t = f32(0.99999988)
                if 0.0 <= f32(old - f32(0.99999988)):
                    t = 1.0
            else:
                while True:
                    t = f32(t - f32(1.0 - entry))
                    new_cycle += 1
                    if not (1.0 <= t):
                        break
        if f32(info.cur - t) <= float(new_cycle - cycle):
            info.cur = t
            info.cycle = new_cycle


# ------------------------------------------------------------------------------------------------------------------------
def snapshot_same(info, e):
    return (fb(info.cur) == e['cur'] and fb(info.old) == e['old'] and info.cycle == e['cycle'] and info.ocycle == e['ocycle'] and
            fb(info.gt) == e['gt'] and fb(info.gw) == e['gw'] and fb(info.w) == e['w'] and fb(info.rate) == e['rate'] and
            info.inst == (e['inst'] != 0) and info.anim == e['anim'] and info.pool_index == e['idx'])


def tree_same(tree, e):
    if e['root'] is None:
        return tree.root is None and not tree.leaves
    return (tree.root is not None and snapshot_same(tree.root, e['root']) and len(tree.leaves) == len(e['leaves']) and
            all(snapshot_same(a, b) for a, b in zip(tree.leaves, e['leaves'])))


def clips_of(slots):
    clips = [(0.0, False, 0.0)] * SLOT_COUNT
    for s in slots:
        clips[s['anim']] = (bf(s['freq']), bool(s['loop']), bf(s['entry']))
    return clips


def apply(tree, op):
    k = op['op']
    try:
        if k == 'set':
            tree.set_goal_weight(op['anim'], bf(op['gw']), bf(op['gt']), bf(op['rate']), op['restart'])
        elif k == 'time':
            tree.set_time(op['anim'], bf(op['time']))
        elif k == 'clear':
            tree.clear_tree_goal_weights(op['anim'], bf(op['blend']))
        elif k == 'update':
            tree.update_client_info(bf(op['dtime']))
        elif k == 'setrate':
            tree.set_rate(op['anim'], bf(op['rate']))
        elif k == 'cleargoal':
            tree.clear_goal_weight(op['anim'], bf(op['blend']))
        elif k == 'free':
            tree.free_tree()
        elif k == 'fill':
            for _ in range(op['count']):
                tree.set_time(op['anim'], bf(op['time']))
                tree.set_goal_weight(op['anim'], 1.0, bf(op['gt']), 1.0, True)
        else:
            raise ValueError(k)
    except Exhausted as e:
        return str(e)
    return None


def run_setters(path):
    data = json.load(gzip.open(path, 'rt'))
    steps = failures = 0
    for number, c in enumerate(data['cases']):
        clips = clips_of(c['slots'])
        pool = Pool()
        trees = [Tree(clips, pool) for _ in range(c['trees'])]
        aborted = False
        for si, step in enumerate(c['steps']):
            op = step['op']
            error = apply(trees[op['tree']], op)
            if step['error'] is not None:
                if error != step['error']:
                    failures += 1
                aborted = True
                break
            ok = error is None
            for i, t in enumerate(trees):
                ok = ok and tree_same(t, step['trees'][i])
            ok = ok and pool.next_free(8) == step['pool']['head'] and pool.free_count == step['pool']['free']
            for i in range(len(trees)):
                for leaf in step['trees'][i]['leaves']:
                    ok = ok and sum(t.refs[leaf['anim']] for t in trees) == leaf['refs']
                for q in step['queries'][i]:
                    ok = ok and trees[i].has_finished(q['anim']) == (q['finished'] != 0) and fb(trees[i].get_weight(q['anim'])) == q['weight']
            if not ok:
                failures += 1
                print('setter case', number, 'step', si, op['op'], 'differs')
                aborted = True
                break
            steps += 1
        if not aborted:
            ex = c.get('exhaust')
            if ex:
                tree = trees[0]
                restarts, err = 0, None
                while err is None:
                    tree.set_time(ex['anim'], bf(ex['time']))
                    try:
                        tree.set_goal_weight(ex['anim'], 1.0, bf(ex['gt']), 1.0, True)
                    except Exhausted as e:
                        err = str(e)
                    restarts += 1
                good = (restarts == ex['restarts'] and err == ex['error'] and pool.free_count == ex['free_at_error'] and
                        tree_same(tree, ex['tree_at_error']) and tree.refs[ex['anim']] == ex['refs_at_error'])
                failures += 0 if good else 1
            ex = c.get('exhaust_new')
            if ex:
                tree = trees[0]
                tree.set_goal_weight(0, 1.0, 0.0, 1.0, False)
                tree.set_goal_weight(ex['anim'], 1.0, bf(ex['gt']), 1.0, False)
                for _ in range(ex['restarts']):
                    tree.set_time(ex['anim'], bf(ex['time']))
                    tree.set_goal_weight(ex['anim'], 1.0, bf(ex['gt']), 1.0, True)
                before = pool.free_count
                err = None
                try:
                    tree.set_goal_weight(ex['fresh'], 1.0, 0.0, 1.0, False)
                except Exhausted as e:
                    err = str(e)
                good = (before == ex['free_before'] and err == ex['error'] and pool.free_count == ex['free_at_error'] and
                        tree_same(tree, ex['tree_at_error']) and tree.refs[ex['fresh']] + 1 == ex['fresh_string_refs'] and
                        tree.get_info(ex['fresh']) is None)
                failures += 0 if good else 1
    print('setter corpus: %d operations over %d cases, %d mismatches' % (steps, len(data['cases']), failures))
    return failures


def run_lifecycle(path):
    data = json.load(gzip.open(path, 'rt'))
    steps = failures = errors = 0
    counts = {}
    for number, c in enumerate(data['cases']):
        clips = clips_of(c['slots'])
        pool = Pool()
        slots = [Tree(clips, pool) for _ in range(c['trees'])]
        every = list(slots)               # every tree ever created: the string table is shared by all of them
        for si, step in enumerate(c['steps']):
            op = step['op']
            counts[op['op']] = counts.get(op['op'], 0) + 1
            if op['op'] == 'create':
                slots[op['tree']] = Tree(clips, pool)
                every.append(slots[op['tree']])
                error = None
            else:
                error = apply(slots[op['tree']], op)
            if error != step['error']:
                failures += 1
                print('lifecycle case', number, 'step', si, op['op'], 'error', error, 'expected', step['error'])
                break
            errors += 1 if error else 0
            ok = True
            for i, t in enumerate(slots):
                ok = ok and tree_same(t, step['trees'][i])
            ok = ok and pool.next_free(8) == step['pool']['head'] and pool.free_count == step['pool']['free']
            for i in range(len(slots)):
                for leaf in step['trees'][i]['leaves']:
                    ok = ok and sum(t.refs[leaf['anim']] for t in every) == leaf['refs']
                for q in step['queries'][i]:
                    t = slots[i]
                    ok = ok and (t.has_finished(q['anim']) == (q['finished'] != 0) and fb(t.get_weight(q['anim'])) == q['weight'] and
                                 fb(t.get_time(q['anim'])) == q['time'])
            if not ok:
                failures += 1
                print('lifecycle case', number, 'step', si, op['op'], 'differs')
                break
            steps += 1
        else:
            held = [sum(t.refs[a] for t in every) for a in range(1, SLOT_COUNT)]
            if held != c['final_refs'] or pool.next_free(8) != c['final_pool']['head'] or pool.free_count != c['final_pool']['free'] or \
                    pool.string_references != sum(held):
                failures += 1
                print('lifecycle case', number, 'final state differs')
    print('lifecycle corpus: %d operations over %d cases (%d client allocation errors), %d mismatches; ops %s' %
          (steps, len(data['cases']), errors, failures, counts))
    return failures


if __name__ == '__main__':
    bad = run_setters(os.path.join(HERE, 'Data', 'xanim_setters.json.gz'))
    bad += run_lifecycle(os.path.join(HERE, 'Data', 'xanim_lifecycle.json.gz'))
    sys.exit(1 if bad else 0)
