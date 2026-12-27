"""Retail differential for the GENERAL XAnim tree runtime (Plugins/T6Content/Source/T6Content/Content/T6XAnimTree*.cs), computed by
running the real t6mp.exe client routines in unicorn. Writes Data/xanim_tree.json.gz. It covers what the three viewmodel corpora
(xanim.json.gz, xanim_setters.json.gz, xanim_lifecycle.json.gz: a flat root over leaves, flags 0, no notifies) cannot: nested blend nodes,
sync / loopsync nodes, complete goal weights, knobs, the tree / strict clears, tree clones, and the client and server notetrack delivery.

Nothing here emulates the runtime: the client's own code runs over the client's own globals (XAnimInfo pool 0x02b6ee40, the script-string
table, an XAnim_s built by the client's own XAnimCreateAnims / XAnimCreate / XAnimBlend / XAnimSetupSyncNodes_r).

  XAnimSetupSyncNodes_r            0x008de350(XAnim_s*, animIndex, flags)            (anims, 0, 0) as Scr_EndLoadAnimTrees calls it
  XAnimSetGoalWeight               0x005e27c0(DObj*, anim, gw, gt, rate, notifyName, notifyType, bRestart, cmdIndex)
  XAnimSetCompleteGoalWeight       0x0047a150(same)                                  -> XAnimSetCompleteGoalWeightNode 0x008df880
  XAnimSetGoalWeightKnob           0x006a97d0(DObj*, anim, gw, gt, rate, notifyName, notifyType, bRestart, cmdIndex)
  XAnimSetCompleteGoalWeightKnob   0x00458c10(same)                                  -> XAnimClearGoalWeightKnobInternal 0x008ddfc0
  XAnimSetGoalWeightKnobAll        0x00605520(DObj*, anim, rootIndex, gw, gt, rate, notifyName, notifyType, bRestart, cmdIndex)
  XAnimSetCompleteGoalWeightKnobAll 0x00703aa0(same)
  XAnimClearGoalWeight             0x0040aed0(tree, anim, blend, cmd), XAnimClearTreeGoalWeights 0x00606370(tree, anim, blend, cmd),
  XAnimClearTreeGoalWeightsStrict  0x0043f840(tree, anim, blend, cmd)
  XAnimSetTime 0x00464bc0(tree, anim, time, cmdIndex), XAnimResetAnimMap 0x006b90c0(DObj*, infoIndex), XAnimSetAnimRate 0x0042f0b0, XAnimGetTime 0x006be0e0, XAnimGetWeight 0x004535c0, XAnimHasFinished 0x00480d50
  XAnimCloneAnimTree               0x00454e70(from, to)                              -> XAnimCloneAnimTree_r 0x008de500
  XAnimFreeTree                    0x006e8910(tree, Free = 0)
  the update: XAnimUpdateOldTime 0x008ded00 and XAnimUpdateTimeAndNotetrack 0x008dea30 (DObjUpdateClientInfo 0x0043a6c0 past its lock)
    with notify flags 0..3: XAnimProcessServerNotify 0x008dd920 -> NotifyServerNotetrack 0x008dd8a0, XAnimProcessClientNotify 0x008dd0f0 ->
    XAnimClientNotifyList::AddNotify 0x006b31e0; sync nodes through XAnimGetAverageRateFrequency 0x008dcec0,
    XAnimUpdateTimeAndNotetrackSyncSubTree 0x008de910 and XAnimUpdateInfoSync 0x008de6f0.

What is NOT the client's (the only hooks):
  * critical sections 0x00453100 / 0x00524a70 (single threaded harness; the balance is asserted),
  * the XAnim_s / tree allocator callback (returns zeroed harness memory),
  * DB_FindXAssetHeader 0x008dc980 as XAnimCreate calls it (returns the harness XAnimParts of that name),
  * DB_IsXAssetDefault 0x0045bbc0 as XAnimSetupSyncNodes_r calls it (answers from the case's `default` flag of the animation),
  * Com_Error 0x004ecfd0: an ERR_DROP does not return in the client; the harness records it as the outcome and ends the case,
  * va 0x00539660 (XAnimGetAnimDebugName's "%i" of a blend node, for an error text): the client's thread-local format buffer is not
    set up, the harness formats the number,
  * the main-thread test of XAnimAddClientNotify (0x006c0f10) reads real memory: the harness makes the calling thread the main thread,
  * with no server notify list (g_currList null) NotifyServerNotetrack calls Scr_AddConstString 0x0066b740 and Scr_NotifyNum 0x004f6260:
    both are recorded and skipped (the script VM is not part of the runtime),
  * g_clientList (0x02baee48) and g_currList (0x02baee4c) point at harness buffers, as their callers' stack locals do,
  * the thread-local command recorder is null (recording off); the demo-playback predicate XAnimSetTime asks (0x00510790) answers the
    operation's `demo` flag.
Notify names and notetrack names are real script strings made by the client's SL_GetString (0x005e8b20); every reference count the corpus
records is read from the client's string table. Floats are recorded as IEEE bit patterns.
"""
import gzip
import json
import os
import random
import struct
import sys

from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

from t6mp_image import T6mpImage, STACK, TEB, BASE, HEAP, HEAP_SIZE, STACK_SIZE

HERE = os.path.dirname(os.path.abspath(__file__))
NODES = 0x02b6ee40
POOL = 4096
STRINGS_PTR = 0x02c22aa4
END_NAME = 0x02baee40
CLIENT_LIST = 0x02baee48
CURR_LIST = 0x02baee4c
MAIN_THREAD_ID = 0x0287f9a0

SETUP_SYNC = 0x008de350
SET_GOAL_WEIGHT, SET_COMPLETE = 0x005e27c0, 0x0047a150
SET_KNOB, SET_COMPLETE_KNOB = 0x006a97d0, 0x00458c10
SET_KNOB_ALL, SET_COMPLETE_KNOB_ALL = 0x00605520, 0x00703aa0
CLEAR_GOAL_WEIGHT, CLEAR_TREE, CLEAR_STRICT = 0x0040aed0, 0x00606370, 0x0043f840
SET_TIME, SET_RATE = 0x00464bc0, 0x0042f0b0
GET_TIME, GET_WEIGHT, HAS_FINISHED = 0x006be0e0, 0x004535c0, 0x00480d50
CLONE_TREE, FREE_TREE, CREATE_TREE = 0x00454e70, 0x006e8910, 0x00423e10
RESET_ANIM_MAP = 0x006b90c0
DEMO_PLAYING = 0x00510790
UPDATE_OLD_TIME, UPDATE_TIME = 0x008ded00, 0x008dea30
POOL_INIT, POOL_INIT_END = 0x00410770, 0x004107b6
SL_INIT, SL_GET_STRING = 0x0061a670, 0x005e8b20
CREATE_ANIMS, XANIM_CREATE, XANIM_BLEND = 0x004cef50, 0x006d0600, 0x00458da0
DB_FIND, DB_IS_DEFAULT = 0x008dc980, 0x0045bbc0
CRIT_ENTER, CRIT_LEAVE = 0x00453100, 0x00524a70
COM_ERROR = 0x004ecfd0
VA = 0x00539660
SCR_ADD_CONST_STRING, SCR_NOTIFY_NUM = 0x0066b740, 0x004f6260
NO_CMD = 0xffffffff
NODE = '<HhHHHHHHHHIIIhhIIIIB'
MODEL_BONES = 12
NOTE_NAMES = ['end', 'fire', 'footstep', 'sound_a', 'reload_start', 'detach', 'jumpcut']
NOTIFY_NAMES = ['done', 'flagged', 'deploy']


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def fb(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


class ComError(Exception):
    pass


class World:
    """One fresh client image per case: pool, string table, the case's XAnim_s, a DObj + XAnimTree_s per tree."""

    def __init__(self, spec):
        t = self.t = T6mpImage()
        uc = t.uc
        self.spec = spec
        self.crit_depth = 0
        self.direct = []
        uc.hook_add(UC_HOOK_CODE, self.on_enter, begin=CRIT_ENTER, end=CRIT_ENTER)
        uc.hook_add(UC_HOOK_CODE, self.on_leave, begin=CRIT_LEAVE, end=CRIT_LEAVE)
        uc.hook_add(UC_HOOK_CODE, self.on_error, begin=COM_ERROR, end=COM_ERROR)
        uc.hook_add(UC_HOOK_CODE, self.on_va, begin=VA, end=VA)
        uc.hook_add(UC_HOOK_CODE, self.on_add_const_string, begin=SCR_ADD_CONST_STRING, end=SCR_ADD_CONST_STRING)
        uc.hook_add(UC_HOOK_CODE, self.on_notify_num, begin=SCR_NOTIFY_NUM, end=SCR_NOTIFY_NUM)
        self.demo = False
        uc.hook_add(UC_HOOK_CODE, self.on_demo_playing, begin=DEMO_PLAYING, end=DEMO_PLAYING)
        tls = t.alloc(64)
        block = t.alloc(0x2000)
        t.w32(TEB + 0x2c, tls)
        t.w32(0x343aa74, 0)
        t.w32(tls, block)
        t.w32(block + 0x5c, 7)
        t.w32(MAIN_THREAD_ID, 7)
        uc.reg_write(UC_X86_REG_ESP, STACK - 0x100)
        uc.emu_start(POOL_INIT, POOL_INIT_END)
        t.call(SL_INIT)
        self.note_ids = [self.sl_string(n) for n in NOTE_NAMES]
        self.notify_ids = [self.sl_string(n) for n in NOTIFY_NAMES]
        t.w32(END_NAME, self.note_ids[0])
        self.alloc_cb = t.alloc(16)
        t.write(self.alloc_cb, b'\xc3')
        uc.hook_add(UC_HOOK_CODE, self.on_alloc, begin=self.alloc_cb, end=self.alloc_cb)
        uc.hook_add(UC_HOOK_CODE, self.on_find, begin=DB_FIND, end=DB_FIND)
        uc.hook_add(UC_HOOK_CODE, self.on_is_default, begin=DB_IS_DEFAULT, end=DB_IS_DEFAULT)
        entries = spec['entries']
        name = self.cstr('TREE')
        self.anims = t.call(CREATE_ANIMS, [name, len(entries), self.alloc_cb])
        self.bones = [0x300 + i * 7 for i in range(MODEL_BONES)]
        self.part_ptr = {}
        self.defaults = {}
        self.entry_names = {}
        for index, entry in enumerate(entries):
            if entry['kind'] == 'leaf':
                nm = 'anim%d' % index
                self.part_ptr[nm] = self.make_parts(nm, entry)
                self.defaults[nm] = entry.get('default', False)
                t.call(XANIM_CREATE, [self.anims, index, self.cstr(nm)])
        for index, entry in enumerate(entries):
            if entry['kind'] == 'blend':
                t.call(XANIM_BLEND, [self.anims, index, self.cstr('node%d' % index), entry['children'], entry['num'], entry['flags']])
        t.call(SETUP_SYNC, [self.anims, 0, 0])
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
        for entnum in spec['entnums']:
            dobj = t.alloc(0x100)
            t.write(dobj + 6, struct.pack('<H', entnum))
            t.write(dobj + 9, bytes([1]))
            t.w32(dobj + 0x78, models)
            tree = t.call(CREATE_TREE, [self.anims, self.alloc_cb])
            t.w32(dobj, tree)
            self.dobjs.append(dobj)
            self.trees.append(tree)

    def close(self):
        uc = self.t.uc
        for address, size in ((BASE, (len(self.t.img) + 0xfff) & ~0xfff), (HEAP, HEAP_SIZE), (STACK - STACK_SIZE, STACK_SIZE * 2), (TEB, 0x10000)):
            uc.mem_unmap(address, size)
        self.t = None

    # ----- harness hooks -----
    def ret(self, uc, value=None):
        esp = uc.reg_read(UC_X86_REG_ESP)
        if value is not None:
            uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
        uc.reg_write(UC_X86_REG_EIP, struct.unpack('<I', self.t.read(esp, 4))[0])
        uc.reg_write(UC_X86_REG_ESP, esp + 4)

    def args(self, uc, n):
        esp = uc.reg_read(UC_X86_REG_ESP)
        return struct.unpack('<%dI' % n, self.t.read(esp + 4, 4 * n))

    def on_enter(self, uc, address, size, user):
        self.crit_depth += 1
        self.ret(uc)

    def on_leave(self, uc, address, size, user):
        self.crit_depth -= 1
        self.ret(uc)

    def on_error(self, uc, address, size, user):
        code, text = self.args(uc, 2)
        message = self.cstring(text)
        # the client formats the message; the format arguments are the strings the harness owns
        esp = uc.reg_read(UC_X86_REG_ESP)
        count = message.count('%')
        varargs = struct.unpack('<%dI' % count, self.t.read(esp + 12, 4 * count)) if count else ()
        out = ''
        k = 0
        i = 0
        while i < len(message):
            if message[i] == '%' and i + 1 < len(message):
                kind = message[i + 1]
                out += self.cstring(varargs[k]) if kind == 's' else str(struct.unpack('<i', struct.pack('<I', varargs[k]))[0])
                k += 1
                i += 2
            else:
                out += message[i]
                i += 1
        uc.emu_stop()
        raise ComError(out)

    def on_va(self, uc, address, size, user):
        fmt, value = self.args(uc, 2)
        text = self.cstring(fmt)
        if text != '%i':
            raise RuntimeError('unexpected va format ' + text)
        self.ret(uc, self.cstr(str(struct.unpack('<i', struct.pack('<I', value))[0])))

    def on_demo_playing(self, uc, address, size, user):
        self.ret(uc, 1 if self.demo else 0)

    def on_alloc(self, uc, address, size, user):
        count, = self.args(uc, 1)
        uc.reg_write(UC_X86_REG_EAX, self.t.alloc(count))

    def on_find(self, uc, address, size, user):
        esp = uc.reg_read(UC_X86_REG_ESP)
        ret, name, _ = struct.unpack('<III', self.t.read(esp, 12))
        uc.reg_write(UC_X86_REG_EAX, self.part_ptr[self.cstring(name)])
        uc.reg_write(UC_X86_REG_EIP, ret)
        uc.reg_write(UC_X86_REG_ESP, esp + 4)

    def on_is_default(self, uc, address, size, user):
        kind, name = self.args(uc, 2)
        self.ret(uc, 1 if self.defaults[self.cstring(name)] else 0)

    def on_add_const_string(self, uc, address, size, user):
        inst, string = self.args(uc, 2)
        self.pending_const = string
        self.ret(uc)

    def on_notify_num(self, uc, address, size, user):
        entnum, classnum, notify, params = self.args(uc, 4)
        self.direct.append({'ent': struct.unpack('<i', struct.pack('<I', entnum))[0], 'notify': self.string_name(notify),
                            'note': self.string_name(self.pending_const)})
        self.ret(uc)

    # ----- helpers -----
    def cstr(self, text):
        a = self.t.alloc(len(text) + 1)
        self.t.write(a, text.encode('latin1') + b'\0')
        return a

    def cstring(self, a):
        if a == 0:
            return '(null)'  # the CRT's "%s" of a null pointer
        out = b''
        while True:
            c = self.t.read(a, 1)
            if c == b'\0':
                return out.decode('latin1')
            out += c
            a += 1

    def sl_string(self, text):
        return self.t.call(SL_GET_STRING, [self.cstr(text), 0, 3])

    def string_name(self, handle):
        """A harness string by its role and position (the port's own handles differ): ['note', i], ['notify', i] or the raw number."""
        if handle == 0:
            return None
        if handle in self.note_ids:
            return ['note', self.note_ids.index(handle)]
        if handle in self.notify_ids:
            return ['notify', self.notify_ids.index(handle)]
        return ['raw', handle]

    def refs(self, handle):
        base = self.t.r32(STRINGS_PTR)
        return self.t.r32(base + handle * 24) & 0xffff

    def make_parts(self, name, entry):
        t = self.t
        p = t.alloc(0x80)
        t.w32(p, self.cstr(name))
        t.write(p + 0x10, bytes([1 if entry['loop'] else 0]))
        t.write(p + 0x21, bytes([len(entry['bones'])]))
        t.write(p + 0x22, bytes([len(entry['notes'])]))
        t.w32(p + 0x34, entry['freq'])
        t.w32(p + 0x3c, entry['entry'])
        nb = t.alloc(64)
        t.write(nb, struct.pack('<%dH' % len(entry['bones']), *[0x300 + b * 7 for b in entry['bones']]))
        t.w32(p + 0x40, nb)
        notes = t.alloc(8 * len(entry['notes']) + 8)
        for k, (note, time) in enumerate(entry['notes']):
            t.write(notes + 8 * k, struct.pack('<HHI', self.note_ids[note], 0, time))
        t.w32(p + 0x60, notes)
        return p

    def r16(self, a):
        return struct.unpack('<H', self.t.read(a, 2))[0]

    def n(self, i):
        return NODES + 64 * i

    # ----- observation -----
    def read_node(self, i):
        raw = self.t.read(self.n(i), struct.calcsize(NODE))
        (nc, ni, nn, nt, prev, nxt, children, parent, anim, a2m, ptr, cur, old, cycle, ocycle, gt, gw, w, rate,
         inst) = struct.unpack(NODE, raw)
        out = {'idx': i, 'anim': anim, 'cur': cur, 'old': old, 'cycle': cycle, 'ocycle': ocycle, 'gt': gt, 'gw': gw, 'w': w,
               'rate': rate, 'inst': inst, 'nchild': nc, 'nidx': ni, 'nname': self.string_name(nn), 'ntype': nt,
               'leaf': 1 if a2m else 0, 'kids': []}
        if a2m:
            out['refs'] = self.refs(a2m)
            # the animToModel string itself: part bits[5], the bone count, then the model bone of every animated bone
            text = self.t.r32(STRINGS_PTR) + a2m * 24 + 4
            out['a2m'] = self.t.read(text, self.t.read(text + 0x14, 1)[0] + 0x15).hex()
        child = children
        guard = 0
        while child:
            out['kids'].append(self.read_node(child))
            child = self.r16(self.n(child) + 0xa)
            guard += 1
            if guard > POOL:
                raise RuntimeError('child list loop')
        return out

    def snapshot_tree(self, tree):
        root = self.r16(self.trees[tree] + 4)
        return self.read_node(root) if root else None

    def pool(self, depth=8):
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

    def string_refs(self):
        return {'note': [self.refs(h) for h in self.note_ids], 'notify': [self.refs(h) for h in self.notify_ids]}

    def queries(self, tree, anims):
        t = self.t
        out = []
        for a in anims:
            finished = t.call(HAS_FINISHED, [self.trees[tree], a]) & 0xff
            t.call(GET_WEIGHT, [self.trees[tree], a])
            weight = fb(f32(t.st0()))
            t.call(GET_TIME, [self.trees[tree], a])
            time = fb(f32(t.st0()))
            out.append({'anim': a, 'finished': finished, 'weight': weight, 'time': time})
        return out

    # ----- the client calls -----
    def notify_handle(self, index):
        return 0 if index is None else self.notify_ids[index]

    def apply(self, op):
        """Runs one operation; returns what the client reported besides the tree state."""
        t = self.t
        k = op['op']
        tree = op.get('tree', 0)
        dobj, tr = self.dobjs[tree], self.trees[tree]
        out = {}
        restart = 1 if op.get('restart') else 0
        if k in ('set', 'setc'):
            fn = SET_GOAL_WEIGHT if k == 'set' else SET_COMPLETE
            out['ret'] = t.call(fn, [dobj, op['anim'], op['gw'], op['gt'], op['rate'], self.notify_handle(op['nname']), op['ntype'], restart, NO_CMD])
        elif k in ('knob', 'cknob'):
            fn = SET_KNOB if k == 'knob' else SET_COMPLETE_KNOB
            out['ret'] = t.call(fn, [dobj, op['anim'], op['gw'], op['gt'], op['rate'], self.notify_handle(op['nname']), op['ntype'], restart, NO_CMD])
        elif k in ('knoball', 'cknoball'):
            fn = SET_KNOB_ALL if k == 'knoball' else SET_COMPLETE_KNOB_ALL
            out['ret'] = t.call(fn, [dobj, op['anim'], op['root'], op['gw'], op['gt'], op['rate'], self.notify_handle(op['nname']), op['ntype'], restart, NO_CMD])
        elif k == 'cleargoal':
            t.call(CLEAR_GOAL_WEIGHT, [tr, op['anim'], op['blend'], NO_CMD])
        elif k == 'clear':
            t.call(CLEAR_TREE, [tr, op['anim'], op['blend'], NO_CMD])
        elif k == 'strict':
            t.call(CLEAR_STRICT, [tr, op['anim'], op['blend'], NO_CMD])
        elif k == 'time':
            self.demo = bool(op.get('demo'))
            t.call(SET_TIME, [tr, op['anim'], op['time'], NO_CMD])
            self.demo = False
        elif k == 'remap':
            # the object's model list changes (a new XModel of other bones), then XAnimResetAnimMap from the tree's root
            model = t.alloc(32)
            t.write(model + 4, bytes([len(op['bones'])]))
            names = t.alloc(2 * len(op['bones']) + 8)
            t.write(names, struct.pack('<%dH' % len(op['bones']), *[0x300 + b * 7 for b in op['bones']]))
            t.w32(model + 8, names)
            models = t.alloc(16)
            t.w32(models, model)
            t.w32(dobj + 0x78, models)
            children = self.r16(tr + 4)
            if children:
                t.call(RESET_ANIM_MAP, [dobj, children])
        elif k == 'rate':
            t.call(SET_RATE, [tr, op['anim'], op['rate']])
        elif k == 'clone':
            t.call(CLONE_TREE, [self.trees[op['from']], tr])
        elif k == 'free':
            t.call(FREE_TREE, [tr, 0])
        elif k == 'update':
            out.update(self.update(tree, op['dtime'], op['flags'], op['list']))
        else:
            raise ValueError(k)
        return out

    def update(self, tree, dtime, flags, use_list):
        """DObjUpdateClientInfo (t6mp 0x0043a6c0) past its lock: XAnimUpdateOldTime, then XAnimUpdateTimeAndNotetrack with the notify flags.
        g_clientList points at a fresh XAnimClientNotifyList when flag 2 is set; g_currList at a fresh 0x40-element list when `use_list`."""
        t = self.t
        client = 0
        server = 0
        if flags & 2:
            client = t.alloc(0x504)
        if use_list:
            server = t.alloc(12)
            elements = t.alloc(12 * 0x40)
            t.write(server, struct.pack('<III', elements, 0x40, 0))
        t.w32(CLIENT_LIST, client)
        t.w32(CURR_LIST, server)
        self.direct = []
        children = self.r16(self.trees[tree] + 4)
        if children:
            parent = t.alloc(0x20)
            scratch = t.alloc(0x10)
            t.call(UPDATE_OLD_TIME, [self.dobjs[tree], children, parent, dtime, 1, scratch])
            children = self.r16(self.trees[tree] + 4)
            if children:
                t.call(UPDATE_TIME, [self.dobjs[tree], children, dtime, flags])
        out = {'client': [], 'server': [], 'direct': self.direct}
        if client:
            count = t.r32(client + 0x500)
            for i in range(count):
                _, note, ntype, nname, frac = struct.unpack('<IIIII', t.read(client + 0x14 * i, 0x14))
                out['client'].append({'note': self.string_name(note), 'type': ntype, 'name': self.string_name(nname), 'frac': frac})
        if server:
            elements, _, count = struct.unpack('<III', t.read(server, 12))
            for i in range(count):
                ent, nname, note, _, percent = struct.unpack('<HHHHI', t.read(elements + 12 * i, 12))
                out['server'].append({'ent': ent, 'notify': self.string_name(nname), 'note': self.string_name(note), 'percent': percent})
        t.w32(CLIENT_LIST, 0)
        t.w32(CURR_LIST, 0)
        return out


# ----- generation -----
def gen_entries(rng, broken, mode=None):
    """A random XAnim_s: entry 0 is a blend node; the children of a blend node are consecutive entries (XAnimBlend)."""
    entries = [None]
    todo = [(0, 0, None, False)]  # index, depth, sync mode of the subtree (None / 'loop' / 'nonloop'), under an additive
    while todo:
        index, depth, sync, additive = todo.pop(0)
        count = rng.randint(1, 5 if depth == 0 else 4)
        first = len(entries)
        flags = 0
        own_sync = sync
        if depth > 0 or rng.random() < 0.25:
            roll = rng.random()
            if sync is None and roll < (0.6 if mode == 'sync' else 0.22):
                own_sync = 'loop' if rng.random() < 0.6 else 'nonloop'
                flags |= 1 if own_sync == 'loop' else 2
            if rng.random() < 0.12 and not additive and depth > 0:
                flags |= 0x10
            if rng.random() < 0.15:
                flags |= 0x40
            if rng.random() < 0.1:
                flags |= 0x8
            if rng.random() < 0.08:
                flags |= 0x20
        if broken == 'nested_sync' and sync is not None and depth > 0 and rng.random() < 0.5:
            flags |= 1 if sync == 'loop' else 2
        if broken == 'both_sync' and depth > 0 and rng.random() < 0.3:
            flags |= 3
        if broken == 'nested_additive' and additive and rng.random() < 0.6:
            flags |= 0x10
        entries[index] = {'kind': 'blend', 'children': first, 'num': count, 'flags': flags}
        for _ in range(count):
            entries.append(None)
        for k in range(count):
            child = first + k
            if depth < 3 and rng.random() < (0.45 if depth == 0 else 0.3) and len(entries) < 40:
                todo.append((child, depth + 1, own_sync, additive or bool(flags & 0x10)))
            else:
                loop = rng.random() < 0.4
                if own_sync == 'loop':
                    loop = True
                elif own_sync == 'nonloop':
                    loop = False
                default = False
                if broken == 'loop_mismatch' and own_sync is not None and rng.random() < 0.4:
                    loop = not loop
                    default = rng.random() < 0.3
                length = rng.choice([0.0, rng.uniform(0.05, 0.5), rng.uniform(0.3, 4.0), rng.uniform(1.0, 8.0)])
                freq = f32(1.0 / length) if length > 0 else rng.choice([0.0, f32(rng.uniform(0.0, 20.0))])
                entry_time = f32(rng.choice([0.0, 0.0, rng.uniform(0.0, 0.95)])) if loop else 0.0
                times = sorted(f32(rng.choice([0.0, rng.uniform(0.0, 1.0), rng.uniform(0.0, 1.0), 0.5, 0.25])) for _ in range(rng.randint(2, 9) if mode == 'notify' else rng.randint(0, 5)))
                notes = [[rng.randint(1, len(NOTE_NAMES) - 2), fb(tm)] for tm in times if tm < 1.0] + [[0, fb(1.0)]]
                bones = sorted(rng.sample(range(MODEL_BONES + 3), rng.randint(0, 8)))
                entries[child] = {'kind': 'leaf', 'freq': fb(freq), 'loop': loop, 'entry': fb(entry_time), 'bones': bones,
                                  'notes': notes, 'default': default}
    return entries


def rand_weight_args(rng):
    gw = rng.choice([1.0, 1.0, 1.0, 0.0, rng.uniform(0.0, 1.0), rng.uniform(0.0, 1.0), 0.0005, 0.001, 0.5, 2.0])
    gt = rng.choice([0.0, 0.0, 0.1, 0.1, 0.2, rng.uniform(0.0, 0.5), rng.uniform(0.0, 2.0), 0.001])
    rate = rng.choice([1.0, 1.0, 1.0, 0.0, rng.uniform(0.2, 2.5), -1.0, 0.5])
    return fb(f32(gw)), fb(f32(gt)), fb(f32(rate))


def gen_ops(rng, entries, trees, mode=None):
    count = len(entries)
    leaves = [i for i, e in enumerate(entries) if e['kind'] == 'leaf']
    blends = [i for i, e in enumerate(entries) if e['kind'] == 'blend']

    def parent_of(index):
        for i, e in enumerate(entries):
            if e['kind'] == 'blend' and e['children'] <= index < e['children'] + e['num']:
                return i
        return 0

    def any_anim():
        r = rng.random()
        if r < 0.7:
            return rng.choice(leaves)
        return rng.choice(blends)

    def notify():
        return (rng.randrange(len(NOTIFY_NAMES)) if rng.random() < (0.7 if mode == 'notify' else 0.45) else None), rng.choice([0, 0, 1, 2, 3])

    ops = []
    for _ in range(rng.randint(8, 60)):
        tree = rng.randrange(trees)
        kinds = ['set', 'setc', 'knob', 'cknob', 'knoball', 'cknoball', 'cleargoal', 'clear', 'strict', 'time', 'rate', 'update', 'clone', 'free']
        weights = [14, 12, 8, 8, 5, 5, 3, 4, 3, 5, 3, 55 if mode else 34, 1 if trees > 1 else 0, 1 if mode is None else 0.3]
        if mode != 'calc':
            # the pose and delta corpora (mode 'calc') keep one model list per object
            kinds.append('remap')
            weights.append(2)
        kind = rng.choices(kinds, weights)[0]
        if kind in ('set', 'setc', 'knob', 'cknob'):
            gw, gt, rate = rand_weight_args(rng)
            nname, ntype = notify()
            ops.append({'op': kind, 'tree': tree, 'anim': any_anim(), 'gw': gw, 'gt': gt, 'rate': rate, 'nname': nname, 'ntype': ntype,
                        'restart': rng.random() < 0.4})
        elif kind in ('knoball', 'cknoball'):
            gw, gt, rate = rand_weight_args(rng)
            anim = rng.choice(leaves)
            root = anim
            for _ in range(rng.randint(1, 4)):
                root = parent_of(root)
            if rng.random() < 0.15:
                root = rng.randrange(count)
            nname, ntype = notify()
            ops.append({'op': kind, 'tree': tree, 'anim': anim, 'root': root, 'gw': gw, 'gt': gt, 'rate': rate, 'nname': nname, 'ntype': ntype,
                        'restart': rng.random() < 0.35})
        elif kind in ('cleargoal', 'clear', 'strict'):
            ops.append({'op': kind, 'tree': tree, 'anim': rng.choice(blends) if kind == 'strict' or rng.random() < 0.5 else any_anim(),
                        'blend': fb(f32(rng.choice([0.0, 0.0, 0.1, 0.2, rng.uniform(0.0, 1.0)])))})
        elif kind == 'time':
            ops.append({'op': 'time', 'tree': tree, 'anim': any_anim(), 'time': fb(f32(rng.choice([0.0, 1.0, 0.99999988, rng.uniform(0.0, 1.0)])))})
            if mode != 'calc' and rng.random() < 0.4:
                # demo playback clamps the time into [0, 1]
                ops[-1]['demo'] = True
                ops[-1]['time'] = fb(f32(rng.choice([-0.5, 0.0, -0.0, 0.25, 1.0, 1.5, 3.0, rng.uniform(-1.0, 2.0)])))
        elif kind == 'remap':
            ops.append({'op': 'remap', 'tree': tree, 'bones': rng.sample(range(MODEL_BONES + 3), rng.randint(3, MODEL_BONES + 2))})
        elif kind == 'rate':
            ops.append({'op': 'rate', 'tree': tree, 'anim': any_anim(), 'rate': fb(f32(rng.choice([1.0, 0.0, 2.0, 0.5, rng.uniform(0.1, 3.0)])))})
        elif kind == 'update':
            ms = rng.choice([1, 8, 16, 16, 17, 33, 50, 50, 100, 200, rng.randint(1, 400), 1000, 2500])
            ops.append({'op': 'update', 'tree': tree, 'dtime': fb(f32(f32(float(ms)) * f32(0.001))), 'ms': ms,
                        'flags': rng.choice([1, 2, 3, 3, 3]) if mode == 'notify' else rng.choice([0, 1, 2, 2, 3, 3, 3]), 'list': rng.random() < 0.6})
        elif kind == 'clone':
            ops.append({'op': 'clone', 'tree': tree, 'from': (tree + 1) % trees})
        else:
            ops.append({'op': 'free', 'tree': tree})
    return ops


def overweight_ops(rng, entries, trees):
    """Directed: a blend node is driven above weight 1, sent back toward 1 or 0, and a descendant then takes a COMPLETE goal weight
    while the node is still above 1 (XAnimSetCompleteGoalWeightNode's `1 < weight` branch), with updates in between."""
    parents = {}
    for i, e in enumerate(entries):
        if e['kind'] == 'blend':
            for k in range(e['num']):
                parents[e['children'] + k] = i
    leaves = [i for i, e in enumerate(entries) if e['kind'] == 'leaf' and parents.get(i, 0) != 0]
    if not leaves:
        return None
    ops = []

    def op_set(kind, anim, gw, gt, restart=False):
        return {'op': kind, 'tree': 0, 'anim': anim, 'gw': fb(f32(gw)), 'gt': fb(f32(gt)), 'rate': fb(1.0), 'nname': None, 'ntype': 0, 'restart': restart}

    def op_update(ms):
        return {'op': 'update', 'tree': 0, 'dtime': fb(f32(f32(float(ms)) * f32(0.001))), 'ms': ms, 'flags': rng.choice([0, 2, 3]), 'list': True}

    for _ in range(rng.randint(2, 5)):
        leaf = rng.choice(leaves)
        chain = []
        node = parents[leaf]
        while node != 0:
            chain.append(node)
            node = parents[node]
        ops.append(op_set('set', leaf, 1.0, 0.0))
        for node in chain:
            ops.append(op_set('set', node, rng.choice([2.0, 3.5, 1.5]), rng.choice([0.0, 0.0, 0.05])))
        ops.append(op_update(rng.choice([16, 50, 100])))
        for node in chain:
            ops.append(op_set('set', node, rng.choice([1.0, 0.0]), rng.choice([0.3, 0.5, 1.0])))
        if rng.random() < 0.5:
            ops.append(op_update(rng.choice([16, 33])))
        kind = rng.choice(['setc', 'setc', 'cknob', 'cknoball'])
        if kind == 'cknoball':
            op = op_set(kind, leaf, rng.choice([1.0, 0.5]), rng.choice([0.2, 0.4]), rng.random() < 0.3)
            op['root'] = rng.choice([0] + chain)
            ops.append(op)
        else:
            ops.append(op_set(kind, leaf, rng.choice([1.0, 0.5, 0.0]), rng.choice([0.2, 0.4, 0.0]), rng.random() < 0.3))
        for _ in range(rng.randint(1, 6)):
            ops.append(op_update(rng.choice([16, 50, 100, 250])))
    return ops


def run_case(rng, broken=None, mode=None):
    entries = gen_entries(rng, broken, mode)
    trees = 2 if rng.random() < 0.35 else 1
    spec = {'entries': entries, 'entnums': [rng.choice([5, 5, 0, 300])] + ([rng.choice([9, 0])] if trees > 1 else [])}
    case = {'spec': spec, 'setup_error': None, 'steps': []}
    try:
        world = World(spec)
    except ComError as e:
        case['setup_error'] = str(e)
        return case
    # the flags XAnimSetupSyncNodes_r left on every blend entry
    case['flags'] = [world.r16(world.anims + 0x14 + 16 * i + 0xc) if e['kind'] == 'blend' else None for i, e in enumerate(entries)]
    case['parents'] = [world.r16(world.anims + 0x14 + 16 * i + 8) for i in range(len(entries))]
    qanims = sorted(rng.sample(range(len(entries)), min(len(entries), 6)))
    case['queries'] = qanims
    ops = overweight_ops(rng, entries, trees) if mode == 'overweight' else None
    if ops is None:
        ops = gen_ops(rng, entries, trees, mode)
    for op in ops:
        step = {'op': op, 'error': None}
        try:
            step['out'] = world.apply(op)
        except ComError as e:
            step['error'] = str(e)
            case['steps'].append(step)
            break
        step['trees'] = [world.snapshot_tree(i) for i in range(trees)]
        step['queries'] = [world.queries(i, qanims) for i in range(trees)]
        step['pool'] = world.pool()
        step['strings'] = world.string_refs()
        case['steps'].append(step)
    assert world.crit_depth == 0, 'unbalanced critical sections'
    world.close()
    return case


def stats(cases):
    """What the corpus exercised, printed so a thin corpus is visible."""
    blends = [e for c in cases for e in c['spec']['entries'] if e['kind'] == 'blend']
    def nodes(n):
        if n is None:
            return
        yield n
        for k in n['kids']:
            yield from nodes(k)
    steps = [s for c in cases for s in c['steps'] if s['error'] is None]
    all_nodes = [n for s in steps for t in s['trees'] for n in nodes(t)]
    depth = 0
    def d(n, k):
        nonlocal depth
        depth = max(depth, k)
        for c in n['kids']:
            d(c, k + 1)
    for s in steps:
        for t in s['trees']:
            if t:
                d(t, 1)
    return {'blend entries': len(blends), 'sync loop': sum(1 for b in blends if b['flags'] & 1), 'sync nonloop': sum(1 for b in blends if b['flags'] & 2),
            'additive': sum(1 for b in blends if b['flags'] & 0x10), 'separate': sum(1 for b in blends if b['flags'] & 0x40),
            'steps': len(steps), 'instances seen': len(all_nodes), 'max instance depth': depth,
            'instances with notify name': sum(1 for n in all_nodes if n['nname']), 'with notify child': sum(1 for n in all_nodes if n['nchild']),
            'setter returned 2': sum(1 for s in steps if s['out'].get('ret') == 2), 'knob-all returned 1': sum(1 for s in steps if s['op']['op'] in ('knoball', 'cknoball') and s['out'].get('ret') == 1),
            'client notifies': sum(len(s['out'].get('client', [])) for s in steps), 'server list notifies': sum(len(s['out'].get('server', [])) for s in steps),
            'direct notifies': sum(len(s['out'].get('direct', [])) for s in steps),
            'setup errors': sorted(set(c['setup_error'] for c in cases if c['setup_error']))}


def main():
    rng = random.Random(0x74726565)
    cases = []
    count = int(os.environ.get('XANIM_TREE_CASES', '400'))
    directed = int(os.environ.get('XANIM_TREE_DIRECTED', '120'))
    broken_kinds = ['nested_sync', 'both_sync', 'nested_additive', 'loop_mismatch']
    for k in range(count):
        broken = broken_kinds[(k // 7) % len(broken_kinds)] if k % 7 == 6 else None
        cases.append(run_case(rng, broken))
        if k % 25 == 24:
            print(k + 1, 'cases', file=sys.stderr)
    for k in range(directed):
        cases.append(run_case(rng, None, 'sync'))
        cases.append(run_case(rng, None, 'notify'))
    for k in range(int(os.environ.get('XANIM_TREE_OVERWEIGHT', '60'))):
        cases.append(run_case(rng, None, 'overweight'))
    path = os.environ.get('XANIM_TREE_OUT') or os.path.join(HERE, 'Data', 'xanim_tree.json.gz')
    with gzip.open(path, 'wt') as f:
        json.dump({'note_names': NOTE_NAMES, 'notify_names': NOTIFY_NAMES, 'cases': cases}, f, separators=(',', ':'))
    print(path, len(cases), 'cases', sum(len(c['steps']) for c in cases), 'steps',
          sum(1 for c in cases if c['setup_error']), 'setup errors', sum(1 for c in cases for s in c['steps'] if s['error']), 'step errors')
    for key, value in stats(cases).items():
        print('  %s: %s' % (key, value))


if __name__ == '__main__':
    main()
