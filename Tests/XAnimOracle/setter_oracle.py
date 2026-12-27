"""Retail differential for the viewmodel XAnim tree's SETTERS, restart / clone creation and allocator / free lifecycle
(Source/BlackOps2CSharp/T6XAnimViewTree.cs), computed by running the real t6mp.exe client routines in unicorn.
Writes Data/xanim_setters.json.gz (a separate corpus from Data/xanim.json.gz, which stays scoped to the per-frame update).

Nothing here emulates a setter: the client's own code runs, over the client's own global state:

  XAnimSetGoalWeight            0x005e27c0(DObj*, animIndex, goalWeight, goalTime, rate, notifyName, notifyType, bRestart, cmdIndex)
    -> XAnimGetInfoIndex_r      0x008dda70   (info lookup, root first)
    -> XAnimRestart             0x008dfad0   (walks to a sync ancestor / the animation's own info)
       -> XAnimInitTime         0x008dec10   (time reset, or CLONE when the instance is mid-play and goalTime/weight != 0)
          -> XAnimCloneInitTime 0x008deb50   (XAnimAllocInfoWithParent + XAnimCloneAnimInfo 0x008de490, bumps the animToModel string)
          -> XAnimClearTreeGoalWeightsInternal 0x008dded0 -> 0x008dddc0 (the old instance fades out)
    -> XAnimAllocInfoIndex      0x008dfc10   (animToModel string via 0x00701620 / 0x0042ec60 / SL 0x00608260, root creation 0x008ddcb0)
       -> XAnimAllocInfoWithParent 0x008ddb50 (the real 4096-node pool: LIFO free list headed by node 0)
    -> XAnimSetGoalWeightNode   0x008de150
  XAnimSetTime                  0x00464bc0(XAnimTree_s*, animIndex, time)
  XAnimHasFinished              0x00480d50(XAnimTree_s*, animIndex), XAnimGetWeight 0x004535c0 (x87 return)
  XAnimClearTreeGoalWeights     0x00606370(XAnimTree_s*, animIndex, blendTime, cmdIndex) (-> 0x008dded0)
  DObjUpdateClientInfo's calls  XAnimUpdateOldTime 0x008ded00 / XAnimUpdateTimeAndNotetrack 0x008dea30 (-> CheckFree 0x008dce30 ->
                                the REAL XAnimFreeInfo 0x008dcce0: pool push, animToModel string release 0x006c4700 / 0x00536580)

The pool is initialised by the client's own initialiser (0x00410770, its 4096-node loop), the script-string table by its own
initialiser (SL_Init 0x0061a670 -> 0x00579780), the XAnim_s by XAnimCreateAnims 0x004cef50 / XAnimCreate 0x006d0600 / XAnimBlend 0x00458da0 exactly as
CG_CreateWeaponViewModelXAnimDefs 0x007de890 builds the "VIEWMODEL" tree (root blend over slots 1..0x57).

What is NOT the client's (the only hooks, none of them an ownership transition):
  * critical sections 0x00453100 / 0x00524a70 (single threaded harness; enter/leave balance is asserted),
  * the XAnim_s allocator callback XAnimCreateAnims takes (returns zeroed harness memory),
  * DB_FindXAssetHeader 0x008dc980 as XAnimCreate calls it (returns the fabricated XAnimParts of the slot),
  * Com_Error 0x004ecfd0 (an ERR_DROP does not return in the client: the harness records it as the outcome 'error'),
  * the two notetrack scans 0x008dd920 / 0x008dd0f0 of the leaf update: no-ops (NOTIFY DELIVERY IS A SEPARATE LATER FAMILY and is
    NOT covered by this corpus; every XAnimParts here has no notetracks and every instance has notifyName 0),
  * the demo-playback predicate 0x00510790 (XAnimSetTime) reads a real global and returns 0 (not demo playback), unhooked,
  * the thread-local command-recording callback (XAnim_s cmdIndex hook at TLS block + 0x1a50) is null, so recording is off.
Floats are recorded as IEEE bit patterns.
"""
import gzip
import json
import os
import random
import struct

from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

from t6mp_image import T6mpImage, STACK, TEB

HERE = os.path.dirname(os.path.abspath(__file__))
NODES = 0x02b6ee40
POOL = 4096
STRINGS_PTR = 0x02c22aa4

SET_GOAL_WEIGHT = 0x005e27c0
SET_TIME = 0x00464bc0
HAS_FINISHED, GET_WEIGHT = 0x00480d50, 0x004535c0
CLEAR_TREE_GOAL_WEIGHTS = 0x00606370
UPDATE_OLD_TIME, UPDATE_TIME = 0x008ded00, 0x008dea30
ALLOC_INFO = 0x008ddb50
POOL_INIT, POOL_INIT_END = 0x00410770, 0x004107b6
SL_INIT = 0x0061a670  # SL_Init: the string table 0x00579780, then the hash free list of 0xc000 entries
CREATE_ANIMS, XANIM_CREATE, XANIM_BLEND = 0x004cef50, 0x006d0600, 0x00458da0
DB_FIND = 0x008dc980
CRIT_ENTER, CRIT_LEAVE = 0x00453100, 0x00524a70
COM_ERROR = 0x004ecfd0
NOTIFY_SCANS = (0x008dd920, 0x008dd0f0)
SLOTS = 0x58
NO_CMD = 0xffffffff
# XAnimInfo: notifyChild, notifyIndex, notifyName, notifyType, prev, next, children, parent, animIndex, animToModel, parts*,
# then XAnimState: currentAnimTime, oldTime, cycleCount, oldCycleCount, goalTime, goalWeight, weight, rate, instantWeightChange.
NODE = '<hhHHHHHHHHIIIhhIIIIB'
MODEL_BONES = 12


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def fb(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


class ComError(Exception):
    pass


class World:
    """One fresh client image per case: pool, string table, XAnim_s, DObj + XAnimTree_s for each tree."""

    def __init__(self, slots, tree_count):
        t = self.t = T6mpImage()
        uc = t.uc
        self.crit_depth = 0
        self.crit_events = 0
        uc.hook_add(UC_HOOK_CODE, self.on_enter, begin=CRIT_ENTER, end=CRIT_ENTER)
        uc.hook_add(UC_HOOK_CODE, self.on_leave, begin=CRIT_LEAVE, end=CRIT_LEAVE)
        uc.hook_add(UC_HOOK_CODE, self.on_error, begin=COM_ERROR, end=COM_ERROR)
        for scan in NOTIFY_SCANS:
            uc.hook_add(UC_HOOK_CODE, self.on_return, begin=scan, end=scan)
        # thread local storage: the TLS slot of [0x343aa74] -> a block whose +0x1a50 (command recording callback) stays null
        tls = t.alloc(64)
        block = t.alloc(0x2000)
        t.w32(TEB + 0x2c, tls)
        t.w32(0x343aa74, 0)
        t.w32(tls, block)
        # the client's own initialisers
        uc.reg_write(UC_X86_REG_ESP, STACK - 0x100)
        uc.emu_start(POOL_INIT, POOL_INIT_END)
        t.call(SL_INIT)
        # XAnim_s built the way CG_CreateWeaponViewModelXAnimDefs does
        self.alloc_cb = t.alloc(16)
        t.write(self.alloc_cb, b'\xc3')
        uc.hook_add(UC_HOOK_CODE, self.on_alloc, begin=self.alloc_cb, end=self.alloc_cb)
        uc.hook_add(UC_HOOK_CODE, self.on_find, begin=DB_FIND, end=DB_FIND)
        name = t.alloc(16)
        t.write(name, b'VIEWMODEL\0')
        self.anims = t.call(CREATE_ANIMS, [name, SLOTS, self.alloc_cb])
        self.bones = [0x300 + i * 7 for i in range(MODEL_BONES)]
        self.parts = {}
        self.part_ptr = {}
        for slot in slots:
            nm = 'slot%d' % slot['anim']
            self.part_ptr[nm] = self.make_parts(slot)
            nmp = t.alloc(16)
            t.write(nmp, nm.encode() + b'\0')
            t.call(XANIM_CREATE, [self.anims, slot['anim'], nmp])
        root = t.alloc(8)
        t.write(root, b'root\0')
        t.call(XANIM_BLEND, [self.anims, 0, root, 1, 0x57, 0])
        # one skeleton shared by every DObj of the case
        model = t.alloc(32)
        t.write(model + 4, bytes([MODEL_BONES]))
        names = t.alloc(64)
        t.write(names, struct.pack('<%dH' % MODEL_BONES, *self.bones))
        t.w32(model + 8, names)
        models = t.alloc(16)
        t.w32(models, model)
        self.models = models
        self.dobjs = []
        self.trees = []
        for _ in range(tree_count):
            dobj = t.alloc(0x100)
            t.write(dobj + 9, bytes([1]))
            t.w32(dobj + 0x78, models)
            tree = t.alloc(0x40)
            t.w32(dobj, tree)
            t.w32(tree, self.anims)
            self.dobjs.append(dobj)
            self.trees.append(tree)
        self.errored = False

    def close(self):
        """Releases the emulated image (a case builds its own; hundreds of them would otherwise exhaust the host's memory)."""
        uc = self.t.uc
        from t6mp_image import BASE, HEAP, HEAP_SIZE, STACK, STACK_SIZE
        for address, size in ((BASE, (len(self.t.img) + 0xfff) & ~0xfff), (HEAP, HEAP_SIZE), (STACK - STACK_SIZE, STACK_SIZE * 2), (TEB, 0x10000)):
            uc.mem_unmap(address, size)
        self.t = None

    # ----- harness hooks -----
    def on_enter(self, uc, address, size, user):
        self.crit_depth += 1
        self.ret(uc)

    def on_leave(self, uc, address, size, user):
        self.crit_depth -= 1
        self.ret(uc)

    def ret(self, uc):
        esp = uc.reg_read(UC_X86_REG_ESP)
        uc.reg_write(UC_X86_REG_EIP, struct.unpack('<I', self.t.read(esp, 4))[0])
        uc.reg_write(UC_X86_REG_ESP, esp + 4)

    def on_return(self, uc, address, size, user):
        self.ret(uc)

    def on_error(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        text = struct.unpack("<I", self.t.read(esp + 8, 4))[0]
        message = self.cstring(text)
        self.errored = True
        uc.emu_stop()
        raise ComError(message)

    def on_alloc(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        count = struct.unpack('<I', self.t.read(esp + 4, 4))[0]
        uc.reg_write(UC_X86_REG_EAX, self.t.alloc(count))

    def on_find(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret, name, _ = struct.unpack('<III', self.t.read(esp, 12))
        uc.reg_write(UC_X86_REG_EAX, self.part_ptr[self.cstring(name)])
        uc.reg_write(UC_X86_REG_EIP, ret)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)

    def cstring(self, a):
        out = b''
        while True:
            c = self.t.read(a, 1)
            if c == b'\0':
                return out.decode('latin1')
            out += c
            a += 1

    def make_parts(self, slot):
        t = self.t
        p = t.alloc(0x80)
        t.write(p + 0x10, bytes([1 if slot['loop'] else 0]))
        t.write(p + 0x21, bytes([len(slot['bones'])]))
        t.w32(p + 0x34, slot['freq'])
        t.w32(p + 0x3c, slot['entry'])
        nb = t.alloc(64)
        t.write(nb, struct.pack('<%dH' % len(slot['bones']), *[0x300 + b * 7 for b in slot['bones']]))
        t.w32(p + 0x40, nb)
        return p

    # ----- the client calls (arguments as the viewmodel code pushes them) -----
    def r16(self, a):
        return struct.unpack('<H', self.t.read(a, 2))[0]

    def n(self, i):
        return NODES + 64 * i

    def set_goal_weight(self, tree, anim, gw, gt, rate, restart):
        self.t.call(SET_GOAL_WEIGHT, [self.dobjs[tree], anim, gw, gt, rate, 0, 0, 1 if restart else 0, NO_CMD])

    def set_time(self, tree, anim, time):
        self.t.call(SET_TIME, [self.trees[tree], anim, time])

    def clear_tree_goal_weights(self, tree, anim, blend):
        self.t.call(CLEAR_TREE_GOAL_WEIGHTS, [self.trees[tree], anim, blend, NO_CMD])

    def has_finished(self, tree, anim):
        return self.t.call(HAS_FINISHED, [self.trees[tree], anim]) & 0xff

    def get_weight(self, tree, anim):
        self.t.call(GET_WEIGHT, [self.trees[tree], anim])
        return fb(f32(self.t.st0()))

    def queries(self, tree, anims):
        return [{'anim': a, 'finished': self.has_finished(tree, a), 'weight': self.get_weight(tree, a)} for a in anims]

    def update(self, tree, dtime):
        """DObjUpdateClientInfo (t6mp 0x0043a6c0) past its lock: the two calls on the tree, flags 3 as the viewmodel pushes."""
        t = self.t
        children = self.r16(self.trees[tree] + 4)
        if children == 0:
            return
        parent = t.alloc(0x20)
        scratch = t.alloc(0x10)
        t.call(UPDATE_OLD_TIME, [self.dobjs[tree], children, parent, dtime, 1, scratch])
        children = self.r16(self.trees[tree] + 4)
        if children:
            t.call(UPDATE_TIME, [self.dobjs[tree], children, dtime, 3])

    def intern_animtomodel(self, anim):
        """Takes ONE more reference on the animToModel string of the slot the way XAnimAllocInfoIndex does (0x00701620 + 0x0042ec60, the real
        string table) and returns the string's reference count: 1 when no instance and no leak held it, more when something still does."""
        t = self.t
        buf = t.alloc(0x800)
        t.call(0x00701620, [self.models, 1, buf])
        handle = t.call(0x0042ec60, [self.part_ptr['slot%d' % anim], buf])
        return self.refs(handle)

    # ----- observation -----
    def refs(self, handle):
        base = self.t.r32(STRINGS_PTR)
        return self.t.r32(base + handle * 24) & 0xffff

    def read_node(self, i):
        raw = self.t.read(self.n(i), struct.calcsize(NODE))
        (nc, ni, nn, nt, prev, nxt, children, parent, anim, a2m, ptr, cur, old, cycle, ocycle, gt, gw, w, rate,
         inst) = struct.unpack(NODE, raw)
        out = {'idx': i, 'anim': anim, 'cur': cur, 'old': old, 'cycle': cycle, 'ocycle': ocycle, 'gt': gt, 'gw': gw, 'w': w,
               'rate': rate, 'inst': inst, 'notify': nn, 'a2m': 1 if a2m else 0, 'prev': prev, 'next': nxt, 'parent': parent}
        if a2m:
            out['refs'] = self.refs(a2m)
        return out

    def snapshot_tree(self, tree):
        root = self.r16(self.trees[tree] + 4)
        out = {'root': None, 'leaves': []}
        if root == 0:
            return out
        out['root'] = self.read_node(root)
        i = self.r16(self.n(root) + 0xc)
        while i:
            out['leaves'].append(self.read_node(i))
            i = self.r16(self.n(i) + 0xa)
        return out

    def pool(self, depth=8):
        """The free list: next `depth` indices from the head, the free count, and a pool-integrity check."""
        raw = self.t.read(NODES, 64 * POOL)
        nxt = [struct.unpack_from('<H', raw, 64 * i + 0xa)[0] for i in range(POOL)]
        order = []
        i = nxt[0]
        count = 0
        while i != 0 and count <= POOL:
            if count < depth:
                order.append(i)
            count += 1
            i = nxt[i]
        return {'head': order, 'free': count}


def rand_state_args(rng):
    gw = rng.choice([1.0, 1.0, 1.0, 0.0, rng.uniform(0.0, 1.0), rng.uniform(0.0, 1.0), 0.0005, 0.001, 0.0010000001, 2.0])
    gt = rng.choice([0.0, 0.0, 0.1, 0.1, 0.2, rng.uniform(0.0, 0.5), rng.uniform(0.0, 2.0), 0.001])
    rate = rng.choice([1.0, 1.0, 0.0, rng.uniform(0.2, 2.5), -1.0])
    return gw, gt, rate


def make_slots(rng, used):
    """All 0x57 slots exist (XAnimBlend root); every slot gets a DISTINCT animToModel bone mask so each leaf's string is its own."""
    masks = rng.sample(range(1, 1 << MODEL_BONES), 0x57)
    slots = []
    for anim in range(1, 0x58):
        length = rng.choice([0.0, rng.uniform(0.05, 0.5), rng.uniform(0.3, 4.0), rng.uniform(1.0, 8.0)])
        freq = f32(1.0 / length) if length > 0 else rng.choice([0.0, f32(rng.uniform(0.0, 20.0))])
        entry = f32(rng.choice([0.0, rng.uniform(0.0, 0.95)]))
        slots.append({'anim': anim, 'freq': fb(freq), 'loop': rng.random() < 0.35, 'entry': fb(entry),
                      'bones': [b for b in range(MODEL_BONES) if masks[anim - 1] >> b & 1]})
    return slots


def gen_ops(rng, anims, with_second):
    ops = []
    if rng.random() < 0.8:
        ops.append({'op': 'set', 'tree': 0, 'anim': 0, 'gw': fb(1.0), 'gt': 0, 'rate': fb(1.0), 'restart': False})
    for first in rng.sample(anims, rng.randint(1, min(3, len(anims)))):
        ops.append({'op': 'set', 'tree': 0, 'anim': first, 'gw': fb(1.0), 'gt': fb(f32(rng.choice([0.0, 0.1, 0.2]))),
                    'rate': fb(f32(rng.choice([1.0, 1.0, 1.25]))), 'restart': False})
    steps = rng.randint(6, 40)
    for _ in range(steps):
        kind = rng.choices(['set', 'restart', 'time', 'clear', 'update', 'other'],
                           [22, 26, 8, 8, 24, 12 if with_second else 0])[0]
        tree = 0
        if kind == 'other':
            tree = 1
            kind = rng.choice(['set', 'restart', 'update'])
        anim = rng.choice(anims + [0] if rng.random() < 0.08 else anims) if kind != 'update' else 0
        if kind in ('set', 'restart'):
            gw, gt, rate = rand_state_args(rng)
            if kind == 'restart':
                gw = rng.choice([1.0, 1.0, gw])
            ops.append({'op': 'set', 'tree': tree, 'anim': anim, 'gw': fb(f32(gw)), 'gt': fb(f32(gt)), 'rate': fb(f32(rate)),
                        'restart': kind == 'restart'})
        elif kind == 'time':
            ops.append({'op': 'time', 'tree': tree, 'anim': anim, 'time': fb(f32(rng.choice([0.0, 1.0, rng.uniform(0.0, 1.0)])))})
        elif kind == 'clear':
            ops.append({'op': 'clear', 'tree': tree, 'anim': rng.choice([0, anim]),
                        'blend': fb(f32(rng.choice([0.0, 0.0, 0.1, 0.2, rng.uniform(0.0, 1.0)])))})
        else:
            ms = rng.choice([1, 8, 16, 16, 17, 33, 50, 100, 200, rng.randint(1, 400)])
            ops.append({'op': 'update', 'tree': tree, 'dtime': fb(f32(f32(float(ms)) * f32(0.001))), 'ms': ms})
    return ops


def run_ops(world, ops, qanims=(0, 1, 2, 3)):
    steps = []
    for op in ops:
        step = {'op': op, 'error': None}
        try:
            if op['op'] == 'set':
                world.set_goal_weight(op['tree'], op['anim'], op['gw'], op['gt'], op['rate'], op['restart'])
            elif op['op'] == 'time':
                world.set_time(op['tree'], op['anim'], op['time'])
            elif op['op'] == 'clear':
                world.clear_tree_goal_weights(op['tree'], op['anim'], op['blend'])
            elif op['op'] == 'update':
                world.update(op['tree'], op['dtime'])
            else:
                raise ValueError(op['op'])
        except ComError as e:
            step['error'] = str(e)
            steps.append(step)
            break
        step['trees'] = [world.snapshot_tree(i) for i in range(len(world.trees))]
        step['queries'] = [world.queries(i, qanims) for i in range(len(world.trees))]
        step['pool'] = world.pool()
        steps.append(step)
    return steps


def generate_case(rng, anim_pool_size=10):
    slots = make_slots(rng, None)
    anims = rng.sample(range(1, 0x58), rng.randint(2, anim_pool_size))
    with_second = rng.random() < 0.4
    ops = gen_ops(rng, anims, with_second)
    world = World(slots, 2 if with_second else 1)
    qanims = [0] + anims[:5]
    steps = run_ops(world, ops, qanims)
    assert world.crit_depth == 0, 'unbalanced critical sections'
    world.close()
    return {'slots': slots, 'trees': 2 if with_second else 1, 'queries': qanims, 'steps': steps}


def restart_case(rng, kind):
    """Directed restart sequences: repeated restarts of one slot (clone ordering), restart with an existing weight."""
    slots = make_slots(rng, None)
    anim = rng.randint(1, 0x57)
    other = rng.choice([a for a in range(1, 0x58) if a != anim])
    ops = [{'op': 'set', 'tree': 0, 'anim': 0, 'gw': fb(1.0), 'gt': 0, 'rate': fb(1.0), 'restart': False}]
    gt = f32(rng.choice([0.1, 0.2, 0.25, 0.5]))
    rate = f32(rng.choice([1.0, 1.0, 1.5, 0.75]))
    ops.append({'op': 'set', 'tree': 0, 'anim': other, 'gw': fb(1.0), 'gt': 0, 'rate': fb(1.0), 'restart': False})
    ops.append({'op': 'set', 'tree': 0, 'anim': anim, 'gw': fb(1.0), 'gt': fb(gt), 'rate': fb(rate), 'restart': True})
    for k in range(rng.randint(2, 7)):
        ops.append({'op': 'update', 'tree': 0, 'dtime': fb(f32(f32(float(rng.choice([16, 33, 50]))) * f32(0.001))), 'ms': 16})
        if kind == 'time' and rng.random() < 0.5:
            ops.append({'op': 'time', 'tree': 0, 'anim': anim, 'time': fb(f32(rng.uniform(0.0, 1.0)))})
        ops.append({'op': 'set', 'tree': 0, 'anim': anim, 'gw': fb(1.0), 'gt': fb(gt if rng.random() < 0.8 else 0.0),
                    'rate': fb(rate), 'restart': True})
        if kind == 'other' and rng.random() < 0.4:
            ops.append({'op': 'set', 'tree': 0, 'anim': other, 'gw': fb(1.0), 'gt': fb(gt), 'rate': fb(rate), 'restart': True})
    for _ in range(rng.randint(3, 10)):
        ops.append({'op': 'update', 'tree': 0, 'dtime': fb(f32(f32(float(rng.choice([16, 50, 100]))) * f32(0.001))), 'ms': 16})
    ops.append({'op': 'clear', 'tree': 0, 'anim': 0, 'blend': fb(f32(rng.choice([0.0, 0.2])))})
    for _ in range(12):
        ops.append({'op': 'update', 'tree': 0, 'dtime': fb(f32(0.25)), 'ms': 250})
    world = World(slots, 1)
    qanims = [0, anim, other]
    steps = run_ops(world, ops, qanims)
    assert world.crit_depth == 0
    world.close()
    return {'slots': slots, 'trees': 1, 'queries': qanims, 'steps': steps}


def exhaust_case(rng):
    """Restart one mid-play slot until the 4095-node pool runs out: every restart clones (SetTime keeps the instance mid-play and
    nothing is updated, so no instance fades out), and the client's own allocation failure (Com_Error) is the outcome."""
    slots = make_slots(rng, None)
    anim = rng.randint(1, 0x57)
    world = World(slots, 1)
    gt = fb(f32(0.2))
    half = fb(f32(0.5))
    ops = [{'op': 'set', 'tree': 0, 'anim': 0, 'gw': fb(1.0), 'gt': 0, 'rate': fb(1.0), 'restart': False},
           {'op': 'set', 'tree': 0, 'anim': anim, 'gw': fb(1.0), 'gt': gt, 'rate': fb(1.0), 'restart': False}]
    steps = []
    for op in ops:
        steps.extend(run_ops(world, [op], (0, 1, 2, 3)))
    restarts = 0
    error = None
    while error is None:
        world.set_time(0, anim, half)
        try:
            world.set_goal_weight(0, anim, fb(1.0), gt, fb(1.0), True)
        except ComError as e:
            error = str(e)
        restarts += 1
        if restarts > 5000:
            raise RuntimeError('pool never exhausted')
    at_error = world.snapshot_tree(0)
    return {'slots': slots, 'trees': 1, 'queries': [0, 1, 2, 3], 'steps': steps,
            'exhaust': {'anim': anim, 'gt': gt, 'time': half, 'restarts': restarts, 'error': error,
                        'free_at_error': world.pool()['free'], 'tree_at_error': at_error,
                        # the string reference XAnimCloneInitTime took before its allocation failed is never released
                        'refs_at_error': next(l['refs'] for l in at_error['leaves'] if l['anim'] == anim)}}


def exhaust_new_case(rng):
    """The pool is filled to the last node (root, one leaf, 4093 clones of it), then a NEW slot is set: XAnimAllocInfoIndex takes the animToModel
    string reference and only then fails to allocate. The string table is asked afterwards whether that reference was released."""
    slots = make_slots(rng, None)
    anim, fresh = rng.sample(range(1, 0x58), 2)
    world = World(slots, 1)
    gt = fb(f32(0.2))
    half = fb(f32(0.5))
    world.set_goal_weight(0, 0, fb(1.0), 0, fb(1.0), False)
    world.set_goal_weight(0, anim, fb(1.0), gt, fb(1.0), False)
    for _ in range(POOL - 3):
        world.set_time(0, anim, half)
        world.set_goal_weight(0, anim, fb(1.0), gt, fb(1.0), True)
    full = world.pool()['free']
    error = None
    try:
        world.set_goal_weight(0, fresh, fb(1.0), 0, fb(1.0), False)
    except ComError as e:
        error = str(e)
    return {'slots': slots, 'trees': 1, 'queries': [0, 1, 2, 3], 'steps': [],
            'exhaust_new': {'anim': anim, 'fresh': fresh, 'gt': gt, 'time': half, 'restarts': POOL - 3, 'free_before': full,
                            'error': error, 'free_at_error': world.pool()['free'], 'tree_at_error': world.snapshot_tree(0),
                            'fresh_string_refs': world.intern_animtomodel(fresh)}}


def main():
    rng = random.Random(0x736574)
    cases = []
    random_cases = int(os.environ.get('XANIM_SETTER_CASES', '300'))
    directed = int(os.environ.get('XANIM_SETTER_DIRECTED', '120'))
    for _ in range(random_cases):
        cases.append(generate_case(rng))
    for k in range(directed):
        cases.append(restart_case(rng, ['plain', 'time', 'other'][k % 3]))
    cases.append(exhaust_case(rng))
    cases.append(exhaust_new_case(rng))
    path = os.environ.get('XANIM_SETTER_OUT') or os.path.join(HERE, 'Data', 'xanim_setters.json.gz')
    with gzip.open(path, 'wt') as f:
        json.dump({'cases': cases}, f, separators=(',', ':'))
    print(path, len(cases), 'cases', sum(len(c['steps']) for c in cases), 'steps')


if __name__ == '__main__':
    main()
