"""Retail differential for the viewmodel XAnim tree's remaining accessors / setters and its production tree lifecycle
(Source/BlackOps2CSharp/T6XAnimViewTree.cs), computed by running the real t6mp.exe client routines in unicorn.
Writes Data/xanim_lifecycle.json.gz. A SEPARATE corpus: Data/xanim.json.gz (per-frame update) and Data/xanim_setters.json.gz
(set / restart / clone / allocator) are not touched.

Nothing here emulates an accessor, a setter or an ownership transition: the client's own code runs over the client's own global state
(XAnimInfo pool 0x00410770, script strings SL_Init 0x0061a670, XAnim_s as CG_CreateWeaponViewModelXAnimDefs builds it), with the same
harness World as setter_oracle.py (its docstring lists the only hooks: critical sections, the XAnim_s / tree allocator callback, the asset
lookup, Com_Error as the observed outcome, the two notetrack scans). NOTIFY DELIVERY IS A SEPARATE LATER FAMILY and is not covered.

Routines compared, all t6mp.exe addresses:
  XAnimGetTime           0x006be0e0(XAnimTree_s*, animIndex)               -> x87 float: currentAnimTime of the animation's FIRST info, 0.0 when
                                                                              the tree has no info or no info of the animation (XAnimGetInfoIndex_r 0x008dda70)
  XAnimSetRate           0x0042f0b0(XAnimTree_s*, animIndex, rate)         -> stores the rate in the first info only
  XAnimClearGoalWeight   0x0040aed0(XAnimTree_s*, animIndex, blend, cmd)   -> XAnimClearGoalWeightInternal 0x008dddc0(info, blend, forceBlendTime = 0, cmd): the
                                                                              single info, NO child walk (the tree variant 0x00606370 walks them)
  XAnimFreeTree          0x006e8910(XAnimTree_s*, Free = 0)                -> XAnimFreeInfo 0x008dcce0 of the root (children first, pool push, string release),
                                                                              then Free(tree, 8) only when non-null; ChangeViewmodelDobj 0x007e2890 calls it with Free = 0 at 0x007e2b9e
  XAnimCreateTree        0x00423e10(XAnim_s*, allocator)                   -> an 8-byte tree with children 0 (ChangeViewmodelDobj calls it at 0x007e2bfe)
plus the setters / update of the setter corpus. ChangeViewmodelDobj's order is replayed exactly: free the old tree, create the new one, then
XAnimClearTreeGoalWeights(tree, 0, 0.0, -1) (0x007e2c58) and XAnimSetGoalWeight root / idle slot (0x007e2c8b / 0x007e2cde), the ADS slot afterwards
(0x007ded30). Compared after every operation: both trees' instances (pool node, slot, weight / goal / time / rate / cycles / instant flag by IEEE bits), the
free list, the animToModel string references and the HasFinished / GetWeight / GetTime answers. At the end of a case the real string table is asked for each
slot's reference count (one reference is taken to ask, so held = count - 1): the references nothing released (a failed allocation's) are visible there.
Floats are recorded as IEEE bit patterns (negative zero, large (+-1000) and denormal rates included; a non-finite or astronomically large rate would make the client's own loop-wrap `do ... while (1.0 <= time)` run forever; no NaN / infinity argument is generated).
"""
import gzip
import json
import os
import random

from setter_oracle import (World, ComError, f32, fb, make_slots, rand_state_args, NO_CMD, POOL, SLOTS)

HERE = os.path.dirname(os.path.abspath(__file__))
GET_TIME, SET_RATE, CLEAR_GOAL_WEIGHT = 0x006be0e0, 0x0042f0b0, 0x0040aed0
FREE_TREE, CREATE_TREE = 0x006e8910, 0x00423e10

RATES = [1.0, 1.0, 0.0, -0.0, -1.0, 0.5, 1.25, 2.5, -2.5, 0.0001, -0.0001, 1e-40, -1e-40, 1000.0, -1000.0]
BLENDS = [0.0, 0.0, 0.1, 0.2, 0.001, 0.0005, 0.5, 1.0, 2.0]


class LifecycleWorld(World):
    """The setter harness plus the accessors, the tree free and the tree creation (the client's own routines)."""

    def get_time(self, tree, anim):
        self.t.call(GET_TIME, [self.trees[tree], anim])
        return fb(f32(self.t.st0()))

    def set_rate(self, tree, anim, rate):
        self.t.call(SET_RATE, [self.trees[tree], anim, rate])

    def clear_goal_weight(self, tree, anim, blend):
        self.t.call(CLEAR_GOAL_WEIGHT, [self.trees[tree], anim, blend, NO_CMD])

    def free_tree(self, tree):
        self.t.call(FREE_TREE, [self.trees[tree], 0])

    def create_tree(self, tree):
        """XAnimCreateTree(anims, allocator): a fresh tree struct; the DObj's tree pointer (+0) follows it."""
        new = self.t.call(CREATE_TREE, [self.anims, self.alloc_cb])
        self.trees[tree] = new
        self.t.w32(self.dobjs[tree], new)

    def queries(self, tree, anims):
        return [{'anim': a, 'finished': self.has_finished(tree, a), 'weight': self.get_weight(tree, a),
                 'time': self.get_time(tree, a)} for a in anims]

    def final_string_references(self):
        """The real string table asked per slot (one reference taken to ask): the references still held."""
        return [self.intern_animtomodel(anim) - 1 for anim in range(1, SLOTS)]


def op_set(tree, anim, gw, gt, rate, restart):
    return {'op': 'set', 'tree': tree, 'anim': anim, 'gw': fb(f32(gw)), 'gt': fb(f32(gt)), 'rate': fb(f32(rate)), 'restart': restart}


def op_time(tree, anim, time):
    return {'op': 'time', 'tree': tree, 'anim': anim, 'time': fb(f32(time))}


def op_clear(tree, anim, blend):
    return {'op': 'clear', 'tree': tree, 'anim': anim, 'blend': fb(f32(blend))}


def op_update(tree, ms):
    return {'op': 'update', 'tree': tree, 'dtime': fb(f32(f32(float(ms)) * f32(0.001))), 'ms': ms}


def op_setrate(tree, anim, rate):
    return {'op': 'setrate', 'tree': tree, 'anim': anim, 'rate': fb(f32(rate))}


def op_cleargoal(tree, anim, blend):
    return {'op': 'cleargoal', 'tree': tree, 'anim': anim, 'blend': fb(f32(blend))}


def op_free(tree):
    return {'op': 'free', 'tree': tree}


def op_create(tree):
    return {'op': 'create', 'tree': tree}


def op_fill(tree, anim, gt, time, count):
    """`count` restarts of one mid-play slot (SetTime keeps it mid-play, nothing updates, so every restart clones): fills the pool natively."""
    return {'op': 'fill', 'tree': tree, 'anim': anim, 'gt': fb(f32(gt)), 'time': fb(f32(time)), 'count': count}


def construct_ops(tree, rng, idle=None, ads=None):
    """ChangeViewmodelDobj + the viewmodel's tree construction: a new tree, the root, the idle slot, then the ADS slot (PlayViewmodelAdsAnim)."""
    ops = [op_create(tree), op_clear(tree, 0, 0.0), op_set(tree, 0, 1.0, 0.0, 1.0, False)]
    ops.append(op_set(tree, idle if idle is not None else rng.choice([1, 2]), 1.0, 0.0, 1.0, False))
    if ads is not None:
        ops.append(op_set(tree, ads, 1.0, 0.0, 0.0, False))
        ops.append(op_time(tree, ads, 1.0))
    return ops


def apply_op(world, op):
    kind = op['op']
    tree = op['tree']
    if kind == 'set':
        world.set_goal_weight(tree, op['anim'], op['gw'], op['gt'], op['rate'], op['restart'])
    elif kind == 'time':
        world.set_time(tree, op['anim'], op['time'])
    elif kind == 'clear':
        world.clear_tree_goal_weights(tree, op['anim'], op['blend'])
    elif kind == 'update':
        world.update(tree, op['dtime'])
    elif kind == 'setrate':
        world.set_rate(tree, op['anim'], op['rate'])
    elif kind == 'cleargoal':
        world.clear_goal_weight(tree, op['anim'], op['blend'])
    elif kind == 'free':
        world.free_tree(tree)
    elif kind == 'create':
        world.create_tree(tree)
    elif kind == 'fill':
        for _ in range(op['count']):
            world.set_time(tree, op['anim'], op['time'])
            world.set_goal_weight(tree, op['anim'], fb(1.0), op['gt'], fb(1.0), True)
    else:
        raise ValueError(kind)


def run_ops(world, ops, qanims, stop_on_error=False):
    """Every operation is followed by the full observation. A client allocation failure (Com_Error) is the observed outcome of that step;
    the sequence goes on unless stop_on_error (the production disposal after a failed construction is part of what is compared)."""
    steps = []
    for op in ops:
        step = {'op': op, 'error': None}
        try:
            apply_op(world, op)
        except ComError as e:
            step['error'] = str(e)
            # Com_Error leaves the allocator outside its critical section (0x008ddb71 leaves it before 0x008ddb7d calls Com_Error)
            assert world.crit_depth == 0, 'error inside a critical section'
        step['trees'] = [world.snapshot_tree(i) for i in range(len(world.trees))]
        step['queries'] = [world.queries(i, qanims) for i in range(len(world.trees))]
        step['pool'] = world.pool()
        steps.append(step)
        if step['error'] is not None and stop_on_error:
            break
    return steps


def finish(world, slots, trees, qanims, steps, extra=None):
    assert world.crit_depth == 0, 'unbalanced critical sections'
    case = {'slots': slots, 'trees': trees, 'queries': qanims, 'steps': steps, 'final_refs': world.final_string_references(),
            'final_pool': world.pool(depth=8)}
    if extra:
        case.update(extra)
    world.close()
    return case


# ----------------------------------------------------------------------------------------------------------------------------
def random_case(rng):
    slots = make_slots(rng, None)
    anims = rng.sample(range(1, 0x58), rng.randint(2, 8))
    trees = 2 if rng.random() < 0.4 else 1
    world = LifecycleWorld(slots, trees)
    qanims = [0] + anims[:5]
    ops = []
    if rng.random() < 0.85:
        ops.append(op_set(0, 0, 1.0, 0.0, 1.0, False))
    for first in rng.sample(anims, rng.randint(1, min(3, len(anims)))):
        ops.append(op_set(0, first, 1.0, f32(rng.choice([0.0, 0.1, 0.2])), f32(rng.choice([1.0, 1.0, 1.25])), False))
    for _ in range(rng.randint(8, 44)):
        kind = rng.choices(['set', 'restart', 'time', 'clear', 'update', 'setrate', 'cleargoal', 'free', 'build'],
                           [16, 20, 6, 6, 20, 10, 10, 4, 5])[0]
        tree = rng.choice([0, 0, 1]) if trees == 2 else 0
        anim = rng.choice(anims + [0] if rng.random() < 0.12 else anims)
        if kind in ('set', 'restart'):
            gw, gt, rate = rand_state_args(rng)
            if kind == 'restart':
                gw = rng.choice([1.0, 1.0, gw])
            ops.append(op_set(tree, anim, gw, gt, rate, kind == 'restart'))
        elif kind == 'time':
            ops.append(op_time(tree, anim, rng.choice([0.0, 1.0, rng.uniform(0.0, 1.0)])))
        elif kind == 'clear':
            ops.append(op_clear(tree, rng.choice([0, anim]), rng.choice(BLENDS + [rng.uniform(0.0, 1.0)])))
        elif kind == 'update':
            ops.append(op_update(tree, rng.choice([1, 8, 16, 16, 17, 33, 50, 100, 200, rng.randint(1, 400)])))
        elif kind == 'setrate':
            ops.append(op_setrate(tree, anim, rng.choice(RATES + [rng.uniform(-3.0, 3.0)])))
        elif kind == 'cleargoal':
            ops.append(op_cleargoal(tree, anim, rng.choice(BLENDS + [rng.uniform(0.0, 1.0)])))
        elif kind == 'free':
            ops.append(op_free(tree))
        else:
            # a weapon switch: the old tree goes (80%: the production free; 20%: not freed, the client leaks it), a new one is built
            if rng.random() < 0.8:
                ops.append(op_free(tree))
            ops.extend(construct_ops(tree, rng, ads=rng.choice([None, 0x55, 0x56, 0x57])))
    return finish_case(world, slots, trees, qanims, ops)


def finish_case(world, slots, trees, qanims, ops):
    steps = run_ops(world, ops, qanims)
    return finish(world, slots, trees, qanims, steps)


def accessor_case(rng, kind):
    """Directed: missing nodes, root versus leaf, active clones, zero / negative rates, transition weights."""
    slots = make_slots(rng, None)
    anim, other = rng.sample(range(1, 0x58), 2)
    absent = rng.choice([a for a in range(1, 0x58) if a not in (anim, other)])
    world = LifecycleWorld(slots, 1)
    qanims = [0, anim, other, absent]
    ops = []
    # a tree with NO info at all: every accessor takes the children == 0 early-out
    for a in (0, anim, absent):
        ops += [op_setrate(0, a, 2.0), op_cleargoal(0, a, 0.2), op_update(0, 16)]
    if kind == 'missing':
        ops += [op_set(0, anim, 1.0, 0.0, 1.0, False)]          # a leaf with the root created for it
        for a in (absent, other, 0, anim):
            ops += [op_setrate(0, a, rng.choice(RATES)), op_cleargoal(0, a, rng.choice(BLENDS))]
        ops += [op_update(0, 50), op_setrate(0, absent, 3.0), op_cleargoal(0, absent, 0.0), op_update(0, 50)]
    elif kind == 'rootleaf':
        ops += [op_set(0, 0, 1.0, 0.0, 1.0, False), op_set(0, anim, 1.0, 0.0, 1.0, False), op_set(0, other, 1.0, 0.2, 1.0, False)]
        ops += [op_update(0, 40), op_update(0, 40)]
        for _ in range(8):
            a = rng.choice([0, anim, other, absent])
            ops += [op_setrate(0, a, rng.choice(RATES)), op_update(0, rng.choice([16, 50])),
                    op_cleargoal(0, a, rng.choice(BLENDS)), op_update(0, rng.choice([16, 50, 200]))]
            ops += [op_set(0, rng.choice([anim, other]), rng.choice([1.0, 0.5, 0.0005]), f32(rng.choice([0.0, 0.1, 0.5])), 1.0, False)]
        ops += [op_cleargoal(0, 0, 0.0), op_update(0, 100), op_clear(0, 0, 0.1), op_update(0, 100), op_update(0, 300)]
    elif kind == 'clones':
        gt, rate = f32(rng.choice([0.1, 0.25, 0.5])), f32(rng.choice([1.0, 1.5, 0.75, -1.0]))
        ops += [op_set(0, 0, 1.0, 0.0, 1.0, False), op_set(0, other, 1.0, 0.0, 1.0, False), op_set(0, anim, 1.0, gt, rate, False), op_update(0, 50)]
        for _ in range(rng.randint(3, 6)):
            ops += [op_set(0, anim, 1.0, gt, rate, True)]      # a clone in front of the playing instance: the FIRST info is the clone
            ops += [op_setrate(0, anim, rng.choice(RATES)), op_cleargoal(0, anim, rng.choice(BLENDS)), op_update(0, rng.choice([16, 33])),
                    op_time(0, anim, rng.choice([0.0, 0.5, 1.0]))]
        ops += [op_update(0, 250), op_update(0, 250), op_update(0, 250)]
    elif kind == 'rates':
        ops += [op_set(0, 0, 1.0, 0.0, 1.0, False)]
        for rate in RATES:
            ops += [op_set(0, anim, 1.0, 0.0, rate, False), op_update(0, 100), op_setrate(0, anim, -rate), op_update(0, 100)]
        ops += [op_setrate(0, 0, 0.0), op_update(0, 100), op_setrate(0, 0, -1.0), op_update(0, 100), op_setrate(0, 0, 1.0), op_update(0, 100)]
    else:  # 'weights': transition weights
        ops += [op_set(0, 0, 1.0, 0.0, 1.0, False)]
        for gw in (0.0005, 0.001, 0.0010000001, 0.3, 0.999, 1.0, 2.0):
            for gt in (0.0, 0.001, 0.1, 0.5):
                ops += [op_set(0, anim, gw, gt, 1.0, False), op_update(0, 16), op_set(0, anim, 0.0, gt, 1.0, False), op_update(0, 16),
                        op_cleargoal(0, anim, gt), op_update(0, 50)]
    return finish_case(world, slots, 1, qanims, ops)


def switch_case(rng, with_other):
    """Directed weapon switches over a shared pool: build, play, free the tree, build the next weapon's (other slots) - optionally next to
    a second tree (a player model) that holds pool nodes and whose lifetime crosses the switches."""
    slots = make_slots(rng, None)
    world = LifecycleWorld(slots, 2 if with_other else 1)
    ops = []
    held = rng.sample(range(1, 0x58), 6)
    if with_other:
        ops += [op_set(1, 0, 1.0, 0.0, 1.0, False), op_set(1, held[0], 1.0, 0.0, 1.0, False), op_set(1, held[1], 1.0, 0.2, 1.0, False)]
    qanims = [0] + held[2:6]
    for round_ in range(rng.randint(3, 6)):
        slot_a, slot_b = rng.sample(range(1, 0x58), 2)
        qanims = sorted(set(qanims + [slot_a, slot_b]))[:8]
        ops += construct_ops(0, rng, idle=slot_a, ads=rng.choice([None, 0x56]))
        ops += [op_update(0, 16), op_set(0, slot_b, 1.0, 0.1, 1.0, True), op_update(0, 16), op_set(0, slot_b, 1.0, 0.1, 1.0, True),
                op_update(0, 33), op_update(0, 50)]
        if with_other and rng.random() < 0.6:
            ops += [op_update(1, 16), op_set(1, held[2], 1.0, 0.1, 1.0, rng.random() < 0.5)]
        ops += [op_free(0)]
        if round_ % 2 == 1:
            ops += [op_free(0)]    # a second XAnimFreeTree of a freed tree: children is 0, nothing happens
    ops += construct_ops(0, rng, idle=1, ads=0x56)
    ops += [op_update(0, 16)]
    if with_other:
        ops += [op_free(1)]
    ops += [op_free(0)]
    return finish_case(world, slots, 2 if with_other else 1, qanims, ops)


def construct_failure_case(rng, left):
    """The pool is filled by a second tree (a root, one slot, then clones of it) until exactly `left` nodes are free; the viewmodel tree is
    then constructed. Its construction runs out of nodes at the (left+1)'th allocation (left 0: the root, 1: the idle slot after the string
    reference was taken, 2: the ADS slot) - the client's own Com_Error, the leaked string reference, the half-built tree. Then the production
    disposal: free that tree (its nodes return), free the filler (everything returns), and construct the tree again (it succeeds)."""
    slots = make_slots(rng, None)
    filler, idle = rng.sample(range(1, 0x56), 2)
    ads_slot = 0x56
    world = LifecycleWorld(slots, 2)
    qanims = [0, filler, idle, ads_slot]
    # root + 1 leaf + k clones hold k + 2 nodes; 4095 are allocatable
    clones = POOL - 1 - 2 - left
    # Each segment is one client call chain: Com_Error is ERR_DROP and never returns into the rest of the segment.
    segments = [[op_set(1, 0, 1.0, 0.0, 1.0, False), op_set(1, filler, 1.0, 0.2, 1.0, False), op_fill(1, filler, 0.2, 0.5, clones)],
                construct_ops(0, rng, idle=idle, ads=ads_slot),
                [op_free(0)], [op_free(1)],
                construct_ops(0, rng, idle=idle, ads=ads_slot),
                [op_update(0, 16), op_free(0)]]
    steps = []
    for segment in segments:
        steps += run_ops(world, segment, qanims, stop_on_error=True)
    errors = sum(1 for s in steps if s['error'] is not None)
    assert errors == 1, 'expected exactly one allocation failure, got %d (left %d)' % (errors, left)
    return finish(world, slots, 2, qanims, steps, {'left': left})


def main():
    rng = random.Random(0x6c6966)
    cases = []
    random_cases = int(os.environ.get('XANIM_LIFECYCLE_CASES', '260'))
    directed_each = int(os.environ.get('XANIM_LIFECYCLE_DIRECTED', '16'))
    for _ in range(random_cases):
        cases.append(random_case(rng))
    for kind in ('missing', 'rootleaf', 'clones', 'rates', 'weights'):
        for _ in range(directed_each):
            cases.append(accessor_case(rng, kind))
    for k in range(directed_each * 2):
        cases.append(switch_case(rng, k % 2 == 1))
    for left in (0, 1, 2):
        cases.append(construct_failure_case(rng, left))
    path = os.environ.get('XANIM_LIFECYCLE_OUT') or os.path.join(HERE, 'Data', 'xanim_lifecycle.json.gz')
    with gzip.open(path, 'wt') as f:
        json.dump({'cases': cases}, f, separators=(',', ':'))
    print(path, len(cases), 'cases', sum(len(c['steps']) for c in cases), 'steps')


if __name__ == '__main__':
    main()
