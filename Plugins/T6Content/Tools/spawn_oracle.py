#!/usr/bin/env python3
"""
Oracle for the spawn system port (Docs/T6SpawnSystem.md): runs t6mp's own g_spawnsystem_mp functions in unicorn over
generated game states and writes self-contained case files that `BlackOps2CSharpTests hud <install> mp_raid spawn`
(Server/GSpawnTests.cs) replays through the C# port and compares byte for byte.

A case file (zlib): the initial memory pieces (address, bytes), the dvars (name, kind, value), the random seed of the
game stream, the operations and the expected outcome (return values, the sha1 of the compared regions).

  python Tools/spawn_oracle.py --out Tools/SpawnOracle [--t6mp PATH] [--list]

Operations (name, int/float args, mirrored by GSpawnTests.cs): sort_points, sort_influencers, add_point, set_base,
clear_base, add_sphere, add_cylinder, remove_sorted, update_player, run_frame, cosf, influence_weight.
"""
import argparse
import hashlib
import os
import struct
import sys
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_strings_oracle as base  # noqa: E402
from unicorn.x86_const import UC_X86_REG_XMM0, UC_X86_REG_EAX, UC_X86_REG_FPCW, UC_X86_REG_MXCSR, UC_X86_REG_ESI  # noqa: E402

SS = 0x2431268
SS_SIZE = 0x4683c
ENT0, ENT_STRIDE = 0x21ef7c0, 0x31c
CL0, CL_STRIDE = 0x2370ba0, 0x57f8
LEVEL = 0x2366b80
HOLDRAND = 0xd51934
CM_WORLD, CM_WORLD_SIZE = 0x2532b30, 0x601c
SV_ENTITIES, SV_ENTITIES_SIZE = 0x28e7d98, 0x8000
CM_NUMSUBMODELS, CM_CMODELS, CM_NUMSTATICMODELS = 0x2531d90, 0x2531d94, 0x2531d54
SV_GENTITIES, SV_GENTITYSIZE = 0x28efd98, 0x28efd9c
NENT = 64
# the stationary box tests' clipMap_t image: a blob the case carries (the port maps it as zone memory; unicorn copies the
# 0x14c-byte clipMap_t header into the cm global, whose pointers lead into the same blob)
CLIP, CLIP_SIZE = base.SCRATCH + 0xA0000, 0x10000
# the pathnode blob (a GameWorldMp, its nodes and node tree): gameWorldMp global 00d70874 points at it
PATHBLOB, PATHBLOB_SIZE = base.SCRATCH + 0xB0000, 0x20000
GAMEWORLDMP_PTR = 0xd70874
CM_GLOBAL, CM_GLOBAL_SIZE = 0x2531d00, 332
# scr_const members the contact code compares classnames with: the t6mp words (all zero in the image) get these values
SCR_CONST = {'touch': (0x24e56be, 0x501), 'trigger': (0x24e56c0, 0x502), 'trigger_use': (0x24e56c2, 0x503),
             'trigger_use_touch': (0x24e56c4, 0x504), 'trigger_radius': (0x24e56ca, 0x505),
             'trigger_box': (0x24e56cc, 0x506), 'trigger_radius_use': (0x24e56d0, 0x507)}
CLASS_KINDS = [None, 'trigger_box', 'trigger_use', 'trigger_use_touch', 'trigger_radius', 'trigger_radius_use']
CLASS_OTHER = 0x1ff
TOUCH_FNS = (0x4790c0, 0x6b07c0, 0x85d6d0, 0x5eb780, 0x6debe0, 0x4643b0, 0x543920)
FAKE_DVARS = SS + 0x4000000 - 0x4000000  # placeholder, replaced below
DVAR_BASE = 0x21080000

# t6mp global holding each dvar pointer (RegisterDvars 0067fca0..006801a5)
DVAR_GLOBALS = {
    'spawnsystem_debug': 0x243123c, 'spawnsystem_debug_visibility': 0x243124c,
    'spawnsystem_friend_influencer_stacking': 0x2431264, 'spawnsystem_enemy_influencer_stacking': 0x2431224,
    'spawnsystem_enemy_spawned_influencer_stacking': 0x2477ac8, 'spawnsystem_sight_check_max_distance': 0x2431220,
    'spawnsystem_sight_height_offset': 0x2477adc, 'spawnsystem_badspawn_damage_delay': 0x2477ac0,
    'spawnsystem_badspawn_aggression_delay': 0x2431260, 'spawnsystem_badspawn_force_record': 0x2431254,
    'spawnsystem_allow_culling': 0x2431214, 'spawnsystem_danger_time': 0x2477acc,
    'spawnsystem_score_cull_time_max': 0x243125c, 'spawnsystem_score_cull_time_min': 0x243121c,
    'spawnsystem_score_cull_percent': 0x2477ab0, 'spawnsystem_score_cull_min_points': 0x2431230,
    'spawnsystem_allow_non_team_spawns': 0x2431238, 'spawnsystem_demo_max_written': 0x2431234,
    'spawnsystem_old_vis_mask': 0x2477ac4, 'spawnsystem_weapon_influencer_sight_check': 0x2477ad4,
    'spawnsystem_weapon_influencer_update_interval': 0x2477ab4, 'spawnsystem_weapon_influencer_min_length': 0x2477ab8,
    'spawnsystem_weapon_influencer_push_through': 0x2477aa8, 'com_maxclients': 0x25e456c,
    'bg_gravity': 0x324d658, 'bg_lowGravity': 0x324f938, 'bg_moonGravity': 0x324f880,
}
BOOL, INT, FLOAT = 1, 6, 2   # dvar_t.type values the t6mp helpers test


class Lcg:
    def __init__(self, seed):
        self.x = seed & 0x7fffffff

    def next(self):
        self.x = (self.x * 1103515245 + 12345) & 0x7fffffff
        return self.x >> 8

    def below(self, n):
        return self.next() % n

    def choice(self, seq):
        return seq[self.below(len(seq))]

    def uniform(self, lo, hi):
        return lo + (hi - lo) * ((self.next() & 0xffff) / 65535.0)


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def u32f(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


class Case:
    def __init__(self, name, seed):
        self.name, self.seed = name, seed
        self.rng = Lcg(seed)
        self.mem = {}          # address -> bytearray piece (kept as sparse byte writes)
        self.dvars = {}        # name -> (kind, value)
        self.ops = []          # (name, [args]) with args int or float
        self.holdrand = 0x1234567 + seed

    # ---- initial memory ----
    def put(self, addr, data):
        self.mem[addr] = bytes(data)

    def pieces(self):
        return sorted(self.mem.items())


def gen_state(case, npoints=40, ninfl=0, nclients=6, tie=True, culling=False, etypes=None, sight=True, bound=3, clientdata=False):
    r = case.rng
    mem = {}

    def w32(a, v):
        mem[a] = struct.pack('<I', v & 0xffffffff)

    def wf(a, v):
        mem[a] = struct.pack('<f', v)

    def ww(a, v):
        mem[a] = struct.pack('<H', v & 0xffff)

    # level
    time = 100000 + r.below(5000)
    w32(LEVEL + 0x798, time)           # level.time
    w32(LEVEL + 0xc, 16)               # num_entities
    w32(LEVEL, CL0)                    # level.clients
    w32(LEVEL + 4, ENT0)               # level.gentities
    w32(LEVEL + 0x48, nclients)        # maxclients
    # dvars
    d = case.dvars
    d['com_maxclients'] = (INT, nclients)
    d['spawnsystem_allow_culling'] = (BOOL, 1 if culling else 0)
    d['spawnsystem_friend_influencer_stacking'] = (BOOL, r.below(2))
    d['spawnsystem_enemy_influencer_stacking'] = (BOOL, r.below(2))
    d['spawnsystem_enemy_spawned_influencer_stacking'] = (BOOL, r.below(2))
    d['spawnsystem_allow_non_team_spawns'] = (BOOL, r.below(2))
    d['spawnsystem_badspawn_force_record'] = (BOOL, r.below(2))
    d['spawnsystem_danger_time'] = (INT, 1000)
    d['spawnsystem_score_cull_time_max'] = (INT, 1000)
    d['spawnsystem_score_cull_time_min'] = (INT, 200)
    d['spawnsystem_score_cull_percent'] = (INT, 50)
    d['spawnsystem_score_cull_min_points'] = (INT, 12)
    d['spawnsystem_demo_max_written'] = (INT, 0)
    d['spawnsystem_old_vis_mask'] = (BOOL, 0)
    d['spawnsystem_sight_check_max_distance'] = (FLOAT, 2600.0)
    d['spawnsystem_sight_height_offset'] = (FLOAT, 65.0)
    d['spawnsystem_debug'] = (BOOL, 0)
    d['spawnsystem_debug_visibility'] = (BOOL, 0)
    d['spawnsystem_weapon_influencer_sight_check'] = (BOOL, 1 if sight else 0)
    d['spawnsystem_weapon_influencer_update_interval'] = (INT, 151)
    d['spawnsystem_weapon_influencer_min_length'] = (FLOAT, 0.1)
    d['spawnsystem_weapon_influencer_push_through'] = (FLOAT, 50.0)
    d['spawnsystem_badspawn_damage_delay'] = (INT, 3000)
    d['spawnsystem_badspawn_aggression_delay'] = (INT, 2000)

    # entities 0..15 (clients 0..nclients-1), spawn point entities 16.. are only referenced by entNum
    for i in range(16):
        e = ENT0 + i * ENT_STRIDE
        w32(e, i)                                     # s.number
        ww(e + 0xd8, (r.choice(etypes) if etypes else (1 if i < nclients else 0x10)))     # eType
        mem[e + 0x134] = struct.pack('<3f', f32(r.uniform(-500, 500)), f32(r.uniform(-500, 500)), f32(r.uniform(0, 100)))
        mem[e + 0x140] = struct.pack('<3f', f32(r.uniform(-30, 30)), f32(r.uniform(-180, 180)), 0.0)
        ww(e + 0x17a, r.below(4))                     # targetname
        ww(e + 0x178, r.below(4))                     # target
        if i < nclients:
            w32(e + 0x154, CL0 + i * CL_STRIDE)       # client
            mem[e + 0xf8 + 3] = bytes([1])            # r.inuse
    for i in range(nclients):
        c = CL0 + i * CL_STRIDE
        w32(c + 4, r.choice([0, 0, 0, 1, 11]))        # ps.pm_type
        mem[c + 0x28] = struct.pack('<3f', f32(r.uniform(-800, 800)), f32(r.uniform(-800, 800)), f32(r.uniform(0, 150)))
        mem[c + 0x1f8] = struct.pack('<3f', 0.0, f32(r.uniform(-180, 180)), 0.0)
        wf(c + 0x208, 60.0)                           # viewHeightCurrent
        w32(c + 0x5428, 2 if i < nclients - 1 else r.choice([1, 2]))   # sess.connected
        w32(c + 0x5410, r.choice([0, 0, 0, 1]))       # sess.sessionState
        w32(c + 0x54f4, 1 + (i & 1) if r.below(10) else 9)           # team
    # spawn system
    pts = SS + 0x1c68
    w32(SS + 0xb268, npoints)
    xs = [f32(v) for v in (-400, -400, -200, 0, 0, 0, 100, 250, 250, 400, 600)] if tie else None
    for i in range(npoints):
        p = pts + i * 0xc0
        x = r.choice(xs) if tie else f32(r.uniform(-700, 700))
        mem[p] = struct.pack('<3f', x, f32(r.uniform(-700, 700)), f32(r.uniform(0, 100)))
        mem[p + 0xc] = struct.pack('<9f', *[f32(r.choice([0.0, 0.0, 5.0, 10.0, 10.0, -20.0, r.uniform(-50, 50)])) for _ in range(9)])
        mem[p + 0x30] = struct.pack('<9f', *[f32(r.choice([0.0, 0.0, 10.0, 50.0])) for _ in range(9)])
        w32(p + 0x54, r.below(16))                    # entNum
        w32(p + 0x58, r.next() & 0x1ff)               # teamMask
        wf(p + 0x5c, f32(r.uniform(-180, 180)))       # yaw
        w32(p + 0x60, i)
        w32(p + 0x68, 0)
        mem[p + 0x6c] = struct.pack('<9i', *[time - r.below(3000) for _ in range(9)])
        mem[p + 0x90] = struct.pack('<9i', *[time + r.choice([-1000, 0, 100, 600, 900, 2500]) for _ in range(9)])
        mem[p + 0xb4] = struct.pack('<3f', *([0.0, 0.0, 0.0] if r.below(3) else [f32(r.uniform(-500, 500)), f32(r.uniform(-500, 500)), 50.0]))
    if clientdata:
        for i in range(nclients):
            cd = SS + 0x1874c + i * 0x2c
            w32(cd + 8, r.choice([0, time - 100, time - 1500, time - 2500, time - 5000]))      # lastSpawnTime
            w32(cd + 0xc, r.choice([0, 0, 0, 1, 2, 4, 8, 9, 10]))                              # flags
            mem[cd + 0x28] = bytes([r.below(2)])
        d['spawnsystem_badspawn_damage_delay'] = (INT, r.choice([1000, 3000]))
        d['spawnsystem_badspawn_aggression_delay'] = (INT, r.choice([1000, 2000]))
    # presets and influencers: built through the ops (add_sphere ...) by the caller; clear tables
    for i in range(256):
        w32(SS + 0xb274 + i * 0x40 + 0x24, 8)         # type = UNUSED as SpawnSystem_Init leaves it
    if ninfl:
        gen_influencers(case, mem, ninfl, time, nclients, bound)
    w32(SS + 0x4682c, 0)                              # demoRecordingEnabled
    case.put_all = mem
    for a, v in mem.items():
        case.put(a, v)
    return time


def gen_influencers(case, mem, n, time, nclients, bound=3):
    """Raw preset / influencer records and the sorted list (ascending bounds.v[0], insertion order on ties)."""
    r = case.rng

    def w32(a, v):
        mem[a] = struct.pack('<I', v & 0xffffffff)

    def wf(a, v):
        mem[a] = struct.pack('<f', v)

    npre = 10
    presets = []
    for i in range(npre):
        p = SS + 0xb274 + i * 0x40
        shape = r.choice([0, 0, 1])
        w32(p + 0x20, i)
        ptype = r.choice([0, 1, 1, 2, 4, 5, 6, 7, 6])
        presets.append((ptype, shape))
        w32(p + 0x24, ptype)      # type
        w32(p + 0x28, shape)
        wf(p + 0x2c, f32(r.uniform(60, 500)))                     # radius
        wf(p + 0x30, f32(r.uniform(50, 300)))                     # originalLength
        wf(p + 0x34, f32(r.choice([40.0, -40.0, 100.0, -200.0, r.uniform(-90, 90)])))   # score
        w32(p + 0x38, r.below(6))                                 # curve (5: raw score)
        w32(p + 0x3c, r.below(2))                                 # markDangerous
    w32(SS + 0xb270, npre)
    infl = []
    for i in range(n):
        p = SS + 0xf274 + i * 0x88
        pre = r.below(npre)
        mem[p] = bytes([1, 1 if r.below(8) else 0, 0, 0])
        w32(p + 4, 0)
        w32(p + 0xc, 0)
        w32(p + 0x10, time + r.choice([-2000, -1000, -1, 0, 500]))   # disableTime
        w32(p + 0x14, r.choice([0x1ff, 0x1ff, 0x6, 0x2, 0x4, 0x1fe, 0x8]))   # teamMask
        w32(p + 0x1c, SS + 0xb274 + pre * 0x40)
        radius = f32(r.uniform(60, 500))
        x = f32(r.uniform(-500, 500))
        y = f32(r.uniform(-500, 500))
        z = f32(r.uniform(0, 100))
        wf(p + 0x20, radius)
        wf(p + 0x24, f32(x - radius))
        wf(p + 0x28, f32(x + radius))
        wf(p + 0x2c, f32(r.uniform(50, 300)))                      # length
        mem[p + 0x30] = struct.pack('<3f', x, y, z)
        ux, uy, uz = r.uniform(-1, 1), r.uniform(-1, 1), r.uniform(-1, 1)
        ln = (ux * ux + uy * uy + uz * uz) ** 0.5 or 1.0
        mem[p + 0x48] = struct.pack('<3f', f32(ux / ln), f32(uy / ln), f32(uz / ln))
        mem[p + 0x74] = struct.pack('<3f', f32(x + ux), f32(y + uy), f32(z + uz))
        wf(p + 0x84, 0.0)
        w32(p + 0x80, time if case.dvars['spawnsystem_weapon_influencer_sight_check'][1] else time - r.below(1000))   # lastUpdateTime: recent when the weapon trace would run
        # entity: 0, or a client (player influencers follow it)
        entity = (r.below(nclients) + 1) if r.below(bound) == 0 else 0
        if presets[pre] == (4, 1):
            entity = 0                 # a vehicle cylinder reads the vehicle (a trap in the port)
        w32(p + 0x18, entity)
        infl.append((f32(x - radius), i))
    order = [i for _, i in sorted(infl, key=lambda t: t[0])]   # stable: ties keep insertion order
    for k, i in enumerate(order):
        w32(SS + 0x182f4 + k * 4, SS + 0xf274 + i * 0x88)
    w32(SS + 0x18734, n)


class Oracle:
    def __init__(self):
        self.m = base.Machine()
        self.uc = self.m.uc
        # 005846f0 (the weapon definition of a Weapon): a fake weapDef whose weapClass (+0x20) is 5 (grenade) for odd weapons
        from unicorn import UC_HOOK_CODE
        self.weapdef = base.SCRATCH + 0x92000
        self.uc.mem_write(self.weapdef, struct.pack('<IIIIIIIII', 0, 0, 0, 0, 0, 0, 0, 0, 5) + bytes(0x40))
        self.uc.mem_write(self.weapdef + 0x100, bytes(0x100))

        def weapon_hook(uc, address, size, user):
            from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP
            esp = uc.reg_read(UC_X86_REG_ESP)
            ret, weapon = struct.unpack('<II', uc.mem_read(esp, 8))
            uc.mem_write(self.weapdef + 0x20, struct.pack('<I', 5 if weapon & 1 else 0))
            uc.reg_write(UC_X86_REG_EAX, self.weapdef)
            uc.reg_write(UC_X86_REG_EIP, ret)
            uc.reg_write(UC_X86_REG_ESP, esp + 4)
        self.uc.hook_add(UC_HOOK_CODE, weapon_hook, begin=0x5846f0, end=0x5846f0)
        # The thread-local trace info (635ef0(3), CM_TempBoxModel / CM_Trace): fs:[0x2c] -> slots[tlsIndex] -> ctx; ctx+0x58 -> table;
        # table[3] -> TraceThreadInfo { checkcount (0xc bytes), box_brush +0xc, box_model +0x10, geoms +0x14 }.
        teb = 0x7ff00000
        tls_index = struct.unpack('<I', bytes(self.uc.mem_read(0x343aa74, 4)))[0]
        self.uc.mem_write(teb + 0x2c, struct.pack('<I', teb + 0x2000))
        self.uc.mem_write(teb + 0x2000 + tls_index * 4, struct.pack('<I', teb + 0x3000))
        self.uc.mem_write(teb + 0x3000 + 0x58, struct.pack('<I', teb + 0x4000))
        self.uc.mem_write(teb + 0x4000 + 3 * 4, struct.pack('<I', teb + 0x5000))
        self.uc.mem_write(teb + 0x5000 + 0xc, struct.pack('<II', teb + 0x5100, teb + 0x5200))
        # the entityHandlers touch functions are recorded, not run: (function, self, other, touched)
        self.touch_log = []

        def touch_hook(uc, address, size, user):
            from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP
            esp = uc.reg_read(UC_X86_REG_ESP)
            ret, a, b, c = struct.unpack('<IIII', uc.mem_read(esp, 16))
            self.touch_log.append((address, (a - ENT0) // ENT_STRIDE, (b - ENT0) // ENT_STRIDE, c))
            uc.reg_write(UC_X86_REG_EIP, ret)
            uc.reg_write(UC_X86_REG_ESP, esp + 4)
        for fn in TOUCH_FNS:
            self.uc.hook_add(UC_HOOK_CODE, touch_hook, begin=fn, end=fn)
        # The Windows process defaults, as the other oracles run: x87 control word 0x27f (53-bit precision), MXCSR 0x1f80.
        self.uc.reg_write(UC_X86_REG_FPCW, 0x27f)
        self.uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)

    def load(self, case):
        uc = self.uc
        # zero the regions the cases touch (the Machine image is shared across cases)
        for a, n in ((SS, SS_SIZE), (ENT0, NENT * ENT_STRIDE), (CL0, 6 * CL_STRIDE), (LEVEL, 0x3000), (CM_WORLD, CM_WORLD_SIZE), (SV_ENTITIES, SV_ENTITIES_SIZE), (CLIP, CLIP_SIZE), (PATHBLOB, PATHBLOB_SIZE)):
            uc.mem_write(a, bytes(n))
        for a, data in case.pieces():
            uc.mem_write(a, data)
        # dvars: fake dvar_t { type @ +0x10, value @ +0x18 } and the pointer globals
        slot = DVAR_BASE
        for name, (kind, value) in case.dvars.items():
            blob = bytearray(0x20)
            struct.pack_into('<I', blob, 0x10, kind)
            if kind == FLOAT:
                struct.pack_into('<f', blob, 0x18, value)
            else:
                struct.pack_into('<i', blob, 0x18, value)
            uc.mem_write(slot, bytes(blob))
            uc.mem_write(DVAR_GLOBALS[name], struct.pack('<I', slot))
            slot += 0x40
        uc.mem_write(HOLDRAND, struct.pack('<I', case.holdrand))
        # the world sector tree's environment: sv.gentities / gentitySize, one cmodel (the clip handle 0) at FAKECM
        self.fakecm = base.SCRATCH + 0x93000
        uc.mem_write(SV_GENTITIES, struct.pack('<II', ENT0, ENT_STRIDE))
        uc.mem_write(CM_NUMSUBMODELS, struct.pack('<I', 1))
        uc.mem_write(CM_CMODELS, struct.pack('<I', self.fakecm))
        uc.mem_write(CM_NUMSTATICMODELS, struct.pack('<I', 0))
        for _, (addr, value) in SCR_CONST.items():
            uc.mem_write(addr, struct.pack('<H', value))
        self.touch_log = []
        if CLIP in case.mem:
            uc.mem_write(CM_GLOBAL, case.mem[CLIP][:CM_GLOBAL_SIZE])
        uc.mem_write(GAMEWORLDMP_PTR, struct.pack('<I', PATHBLOB if PATHBLOB in case.mem else 0))

    def read(self, a, n):
        return bytes(self.uc.mem_read(a, n))

    def scratch(self, data, off=0):
        self.uc.mem_write(base.SCRATCH + off, data)
        return base.SCRATCH + off

    def fargs(self, args):
        """Pack call arguments: ints as dwords, floats as their 32-bit pattern."""
        out = []
        for a in args:
            out.append(u32f(a) if isinstance(a, float) else a & 0xffffffff)
        return out

    def run_op(self, name, args):
        m = self.m
        self.uc.reg_write(UC_X86_REG_FPCW, 0x27f)      # unicorn resets the x87 state per emu_start
        self.uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)
        if name == 'sort_points':
            n = args[0]
            first = SS + 0x1c68
            m.call(0x528560, (first, first + n * 0xc0, n, 0))
            return None
        if name == 'sort_influencers':
            n = args[0]
            first = SS + 0x182f4
            m.call(0x433580, (first, first + n * 4, n, 0))
            return None
        if name == 'sort_scores':
            team, n = args
            first = SS + team * 0x328
            m.call(0x48fec0, (first, first + n * 4, n, team))
            return None
        if name == 'add_point':
            return m.call(0x641d00, (args[0], T_ENT(args[1]))) & 0xff     # (team, ent) -> al
        if name == 'sortpoints_fn':
            m.call(0x647b90)
            return None
        if name == 'set_base':
            mask, x, y, z, angle, score = args
            vec = self.scratch(struct.pack('<3f', x, y, z))
            m.call(0x6d00e0, self.fargs([mask, vec, angle, score]))
            return None
        if name == 'clear_base':
            m.call(0x5777b0, (args[0],))
            return None
        if name == 'cosf':
            m.uc.reg_write(UC_X86_REG_XMM0, u32f(args[0]))
            m.call(0xa74613)
            return struct.unpack('<f', struct.pack('<I', self.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff))[0]
        if name == 'update_player':
            ent, pteam, iteam, vmask, p5 = args
            return m.call(0x5e0390, (T_ENT(ent) if ent >= 0 else 0, pteam, iteam, vmask, p5)) & 0xffffffff
        if name == 'add_sphere':
            typ, x, y, z, radius, score, curve, mask, entnum, timeout, desc = args
            org = self.scratch(struct.pack('<3f', x, y, z))
            d = self.scratch(desc.encode() + b'\0', 0x100)
            # 00450960 SpawnSystem_AddSphereInfluencer(type, origin*, radius, score, curve, mask, entNum, timeout, desc*)
            return m.call(0x450960, self.fargs([typ, org, radius, score, curve, mask, entnum, timeout, d])) & 0xffffffff
        if name == 'add_cylinder':
            typ, ox, oy, oz, fx, fy, fz, ux, uy, uz, radius, length, score, curve, mask, entnum, timeout, desc = args
            org = self.scratch(struct.pack('<3f', ox, oy, oz))
            fw = self.scratch(struct.pack('<3f', fx, fy, fz), 0x20)
            up = self.scratch(struct.pack('<3f', ux, uy, uz), 0x40)
            d = self.scratch(desc.encode() + b'\0', 0x100)
            return m.call(0x60cd70, self.fargs([typ, org, fw, up, radius, length, score, curve, mask, entnum, timeout, d])) & 0xffffffff
        if name == 'remove_sorted':
            idx = args[0]
            infl = SS + 0xf274 + idx * 0x88
            m.call(0x85c0a0, (), edx=infl)          # edx = influencer
            return None
        if name == 'damage':
            victim, attacker, weapon = args
            m.call(0x4cc900, (T_ENT(victim), T_ENT(attacker) if attacker >= 0 else 0, weapon))
            return None
        cm0 = struct.unpack('<I', self.read(CM_CMODELS, 4))[0]
        if name == 'cw_clear':
            self.uc.mem_write(cm0, struct.pack('<6f', *args))     # cmodel 0 mins / maxs
            self.uc.mem_write(cm0 + 0x20, bytes(44))
            m.call(0x886fc0)
            self.uc.mem_write(SV_ENTITIES, bytes(SV_ENTITIES_SIZE))      # SV_SpawnServer's memset(sv)
            return None
        if name == 'cw_link':
            num, contents, leaf = args[0], args[1], args[2]
            e = ENT0 + num * ENT_STRIDE
            self.uc.mem_write(e + 0x118, struct.pack('<I', contents & 0xffffffff))
            self.uc.mem_write(e + 0x11c, struct.pack('<6f', *args[3:9]))
            self.uc.mem_write(cm0 + 0x24, struct.pack('<I', leaf & 0xffffffff))     # leaf.brushContents
            absmin = self.scratch(struct.pack('<3f', *args[3:6]), 0x300)
            absmax = self.scratch(struct.pack('<3f', *args[6:9]), 0x320)
            m.call(0x56b9b0, (SV_ENTITIES + num * 0x20, absmin, absmax, 0))
            return None
        if name == 'cw_unlink':
            m.call(0x6a5000, (SV_ENTITIES + args[0] * 0x20,))
            return None
        if name == 'cw_area':
            mins = self.scratch(struct.pack('<3f', *args[0:3]), 0x300)
            maxs = self.scratch(struct.pack('<3f', *args[3:6]), 0x320)
            lst = base.SCRATCH + 0x94000
            count = m.call(0x5ea190, (mins, maxs, lst, args[7], args[6])) & 0xffffffff
            ids = struct.unpack('<%di' % count, self.read(lst, 4 * count)) if count else ()
            h = 2166136261
            for v in ids:
                h = ((h ^ (v & 0xffffffff)) * 16777619) & 0xffffffff
            return h ^ ((count * 0x9e3779b1) & 0xffffffff)
        if name == 'ent_set':
            (ent, svflags, bmodel, index, kind, contents, handler, etype) = args[:8]
            f = args[8:]
            e = T_ENT(ent)
            w = self.uc.mem_write
            w(e + 0xfa, bytes([svflags & 0xff]))
            w(e + 0xf9, bytes([bmodel & 0xff]))
            w(e + 0xdc, struct.pack('<h', index))
            w(e + 0x176, struct.pack('<H', CLASS_OTHER if kind == 0 else SCR_CONST[CLASS_KINDS[kind]][1]))
            w(e + 0x118, struct.pack('<I', contents & 0xffffffff))
            w(e + 0x172, bytes([handler & 0xff]))
            w(e + 0xd8, struct.pack('<H', etype))
            w(e + 0x100, struct.pack('<3f', *f[0:3]))
            w(e + 0x10c, struct.pack('<3f', *f[3:6]))
            w(e + 0x134, struct.pack('<3f', *f[6:9]))
            w(e + 0x140, struct.pack('<3f', *f[9:12]))
            w(e + 0x11c, struct.pack('<3f', *f[12:15]))
            w(e + 0x128, struct.pack('<3f', *f[15:18]))
            return None
        if name == 'ent_ptrs':
            ent, actor, sentient, vehicle, exclude, team, cmask = args
            e = T_ENT(ent)
            w = self.uc.mem_write
            w(e + 0x158, struct.pack('<I', actor))
            w(e + 0x15c, struct.pack('<I', sentient))
            w(e + 0x168, struct.pack('<I', vehicle))
            w(e + 0x23f, bytes([exclude & 0xff]))
            w(e + 0x173, bytes([team & 0xff]))
            w(e + 0xbc, struct.pack('<I', cmask & 0xffffffff))
            return None
        if name == 'poke32':
            self.uc.mem_write(args[0], struct.pack('<I', args[1] & 0xffffffff))
            return None
        if name == 'client_set':
            ent, pmtype, clientnum, ox, oy, oz = args
            c = CL0 + ent * CL_STRIDE
            self.uc.mem_write(c + 4, struct.pack('<I', pmtype))
            self.uc.mem_write(c + 0x1a0, struct.pack('<I', clientnum))
            self.uc.mem_write(c + 0x28, struct.pack('<3f', ox, oy, oz))
            return None
        if name == 'class_reset':
            for i in range(NENT):       # the classname words differ by construction (the port's scr_const values): not compared
                self.uc.mem_write(T_ENT(i) + 0x176, bytes(2))
            return None
        if name == 'item_set':
            ent, trtype, x, y, z = args
            e = T_ENT(ent)
            self.uc.mem_write(e + 0xc, bytes([trtype & 0xff]))
            self.uc.mem_write(e + 0x18, struct.pack('<3f', x, y, z))
            return None
        if name == 'contact':
            ent = args[0]
            mins = self.scratch(struct.pack('<3f', *args[1:4]), 0x300)
            maxs = self.scratch(struct.pack('<3f', *args[4:7]), 0x320)
            return 1 if (m.call(0x4d8fc0, (mins, maxs, T_ENT(ent))) & 0xff) else 0     # the callers test non-zero
        if name == 'nodes_cyl':
            ox, oy, oz, hasenemy, ex, ey, maxdist, maxheight, maxnodes, typeflags, spawnflags, variant = args
            org = self.scratch(struct.pack('<3f', ox, oy, oz), 0x300)
            buf = base.SCRATCH + 0x96000
            self.uc.mem_write(buf, bytes(0x3000))
            if variant == 0:
                en = self.scratch(struct.pack('<2f', ex, ey), 0x320) if hasenemy else 0
                n = m.call(0x59a060, self.fargs([org, en, maxdist, maxheight, buf, maxnodes, typeflags, spawnflags])) & 0xffffffff
            else:
                n = m.call(0x67ade0, self.fargs([org, maxdist, buf, maxnodes, typeflags, spawnflags])) & 0xffffffff
            return self.path_hash(buf, n)
        if name == 'nearest_node':
            (ox, oy, oz, typeflags, maxdist, height, passent, p10, p11, spawnflags, maxnodes, nplanes) = args[:12]
            pl = args[12:]
            org = self.scratch(struct.pack('<3f', ox, oy, oz), 0x300)
            buf = base.SCRATCH + 0x96000
            self.uc.mem_write(buf, bytes(0x3000))
            cnt = base.SCRATCH + 0x99000
            planes = 0
            if nplanes:
                blob = bytearray(0x40)
                for i in range(nplanes):
                    nx, ny, d = pl[i * 3:i * 3 + 3]
                    struct.pack_into('<2f', blob, i * 8, nx, ny)
                    struct.pack_into('<f', blob, 0x28 + i * 4, d)
                struct.pack_into('<I', blob, 0x3c, nplanes)
                planes = self.scratch(bytes(blob), 0x400)
            r = m.call(0x4eaef0, self.fargs([org, buf, typeflags, maxdist, planes, cnt, maxnodes, height, passent, p10, p11, spawnflags])) & 0xffffffff
            n = struct.unpack('<I', self.read(cnt, 4))[0]
            idx = 0xffffffff if r == 0 else (r - (PATHBLOB + 0x100)) // 0x90
            return (self.path_hash(buf, n) ^ ((idx + 1) * 0x9e3779b1)) & 0xffffffff
        if name == 'traj':
            typ, tr_time, dur, at = args[:4]
            base_v, delta_v = args[4:7], args[7:10]
            tr = T_ENT(8) + 0xc
            self.uc.mem_write(tr, struct.pack('<B3xii3f3f', typ, tr_time, dur, *base_v, *delta_v))
            res = base.SCRATCH + 0x97100
            self.uc.mem_write(res, bytes(12))
            m.call(0x47f7a0, (tr, at, res))
            h = 2166136261
            for v in struct.unpack('<3I', self.read(res, 12)):
                h = ((h ^ v) * 16777619) & 0xffffffff
            return h
        if name == 'sight':
            oldhit, mask = args[0], args[7]
            start = self.scratch(struct.pack('<3f', *args[1:4]), 0x300)
            end = self.scratch(struct.pack('<3f', *args[4:7]), 0x320)
            ctx = self.scratch(struct.pack('<9I', mask & 0xffffffff, 0, 0, 0, 0x3ff, 0x3ff, 0, 0, 0), 0x340)
            return m.call(0x4357d0, (oldhit, start, end, ctx)) & 0xffffffff
        if name == 'sight_full':
            hit0, mask = args[0], args[7]
            start = self.scratch(struct.pack('<3f', *args[1:4]), 0x300)
            end = self.scratch(struct.pack('<3f', *args[4:7]), 0x320)
            ctx = self.scratch(struct.pack('<9I', mask & 0xffffffff, 0, 0, 0, 0x3ff, 0x3ff, 1, 1, 0), 0x340)
            hitp = self.scratch(struct.pack('<i', hit0), 0x380)
            ok = m.call(0x441c10, (hitp, start, end, ctx)) & 0xff
            hit = struct.unpack('<I', self.read(hitp, 4))[0]
            return (hit ^ (ok << 31)) & 0xffffffff
        if name == 'touch_run':
            self.touch_log = []
            m.call(0x5a1460, (T_ENT(args[0]),))
            return self.touch_hash()
        if name == 'touch_ents':
            ent = args[0]
            lst = base.SCRATCH + 0x94800
            self.uc.mem_write(lst, struct.pack('<%di' % (len(args) - 1), *args[1:]))
            self.touch_log = []
            m.call(0x478f40, (T_ENT(ent), len(args) - 1, lst))
            return self.touch_hash()
        if name == 'touches_item':
            client, ent, time = args
            return m.call(0x516800, (CL0 + client * CL_STRIDE, T_ENT(ent), time)) & 0xff
        if name == 'cyl_axis':
            self.uc.reg_write(UC_X86_REG_ESI, SS + 0xf274 + args[0] * 0x88)
            m.call(0x85c110)
            return None
        if name == 'cyl_length':
            self.uc.reg_write(UC_X86_REG_ESI, SS + 0xf274 + args[0] * 0x88)
            m.call(0x85cd60)
            return None
        if name == 'clear_entity':
            m.call(0x42e950, (T_ENT(args[0]),))
            return None
        if name == 'init':
            m.call(0x67ef70, (args[0],))
            return None
        if name == 'run_frame':
            m.call(0x45c800)
            return None
        if name == 'influence_weight':
            curve, r2, d2, score = args
            # st0 result: read through a tiny thunk is awkward; compare via sphere influence instead
            raise RuntimeError('not used')
        raise RuntimeError('unknown op ' + name)

    def path_hash(self, buf, n):
        h = 2166136261
        for i in range(n):
            node, metric, _ = struct.unpack('<IfI', self.read(buf + i * 12, 12))
            idx = (node - (PATHBLOB + 0x100)) // 0x90
            for v in (idx, struct.unpack('<I', struct.pack('<f', metric))[0]):
                h = ((h ^ (v & 0xffffffff)) * 16777619) & 0xffffffff
        return h ^ ((n * 0x9e3779b1) & 0xffffffff)

    def touch_hash(self):
        h = 2166136261
        for rec in self.touch_log:
            for v in rec:
                h = ((h ^ (v & 0xffffffff)) * 16777619) & 0xffffffff
        return h ^ ((len(self.touch_log) * 0x9e3779b1) & 0xffffffff)

    def snapshot(self):
        regions = [(SS, 0x1a8c4), (SS + 0x467e4, SS_SIZE - 0x467e4),
                   (ENT0, NENT * ENT_STRIDE), (CL0, 6 * CL_STRIDE), (CM_WORLD, CM_WORLD_SIZE), (SV_ENTITIES, SV_ENTITIES_SIZE)]
        out = []
        for a, n in regions:
            out.append((a, n, hashlib.sha1(self.read(a, n)).digest()))
        return out


def T_ENT(i):
    return ENT0 + i * ENT_STRIDE


def encode(case, results, snaps):
    out = bytearray()
    out += b'SPC1'
    out += struct.pack('<I', len(case.mem))
    for a, data in sorted(case.mem.items()):
        out += struct.pack('<II', a, len(data)) + data
    out += struct.pack('<I', len(case.dvars))
    for name, (kind, value) in sorted(case.dvars.items()):
        nb = name.encode()
        out += struct.pack('<B', len(nb)) + nb + struct.pack('<B', kind)
        out += struct.pack('<f', value) if kind == FLOAT else struct.pack('<i', value)
    out += struct.pack('<I', case.holdrand)
    out += struct.pack('<I', len(case.ops))
    for name, args in case.ops:
        nb = name.encode()
        out += struct.pack('<B', len(nb)) + nb + struct.pack('<B', len(args))
        for a in args:
            if isinstance(a, float):
                out += b'f' + struct.pack('<f', a)
            elif isinstance(a, str):
                sb = a.encode()
                out += b's' + struct.pack('<B', len(sb)) + sb
            else:
                out += b'i' + struct.pack('<i', a if a < 0x80000000 else a - (1 << 32))
    out += struct.pack('<I', len(results))
    for r in results:
        if isinstance(r, float):
            out += b'f' + struct.pack('<f', r)
        elif r is None:
            out += b'n' + b'\0\0\0\0'
        else:
            out += b'i' + struct.pack('<I', r & 0xffffffff)
    out += struct.pack('<I', len(snaps))
    for a, n, h in snaps:
        out += struct.pack('<II', a, n) + h
    return zlib.compress(bytes(out), 9)


def gen_clip(case, nmodels=4, bsp=False):
    """A random clipMap_t blob at CLIP: nmodels cmodels (model 0 is the world, unused), each a leaf whose leafBrushNode tree
    holds random convex brushes (an axial box plus up to 4 random side planes)."""
    r = case.rng
    img = bytearray(CLIP_SIZE)
    CM_OFF, PL_OFF, SD_OFF, BR_OFF, LB_OFF, ND_OFF = 0x200, 0x800, 0x2600, 0x3800, 0x6900, 0x7000
    st = {'pl': 0, 'sd': 0, 'br': 0, 'lb': 0, 'nd': 0}
    contents_pool = [0x1, 0x2, 0x4, 0x8, 0x10000, 0x400000, 0x40000000, 0x405c0008, 0x2000000]

    def new_brush(bounds):
        center = [(bounds[0][i] + bounds[1][i]) * 0.5 for i in range(3)]
        sides = r.below(5)
        sd0 = st['sd']
        for _ in range(sides):
            n = [r.uniform(-1, 1) for _ in range(3)]
            ln = (n[0] ** 2 + n[1] ** 2 + n[2] ** 2) ** 0.5 or 1.0
            n = [f32(v / ln) for v in n]
            d = f32(sum(n[i] * center[i] for i in range(3)) + r.uniform(-30, 60))
            struct.pack_into('<3ffB', img, PL_OFF + st['pl'] * 20, n[0], n[1], n[2], d, 3)
            struct.pack_into('<III', img, SD_OFF + st['sd'] * 12, CLIP + PL_OFF + st['pl'] * 20, 0, 0)
            st['pl'] += 1
            st['sd'] += 1
        assert st['br'] < 130 and st['pl'] < 380
        contents = r.choice(contents_pool)
        struct.pack_into('<3fI3fII', img, BR_OFF + st['br'] * 96, *bounds[0], contents, *bounds[1], sides, CLIP + SD_OFF + sd0 * 12)
        st['br'] += 1
        return st['br'] - 1, contents

    def gen_tree(depth):
        kind = r.below(10)
        if depth == 0 or kind < 3:
            nb = 1 + r.below(3)
            ids, contents = [], 0
            for _ in range(nb):
                c = [f32(r.uniform(-250, 250)), f32(r.uniform(-250, 250)), f32(r.uniform(-120, 120))]
                h = [f32(r.uniform(6, 90)), f32(r.uniform(6, 90)), f32(r.uniform(6, 60))]
                bid, bc = new_brush(([f32(c[i] - h[i]) for i in range(3)], [f32(c[i] + h[i]) for i in range(3)]))
                ids.append(bid)
                contents |= bc
            return [{'axis': 0, 'count': nb, 'brushes': ids, 'contents': contents}]
        if kind < 5:
            sub = gen_tree(0)
            a, b = gen_tree(depth - 1), gen_tree(depth - 1)
            node = {'axis': r.below(3), 'count': -(1 + r.below(3)), 'dist': f32(r.uniform(-200, 200)),
                    'off0': 1 + len(sub), 'off1': 1 + len(sub) + len(a)}
            node['contents'] = node_or(sub) | node_or(a) | node_or(b)
            return [node] + sub + a + b
        a, b = gen_tree(depth - 1), gen_tree(depth - 1)
        node = {'axis': r.below(3), 'count': 0, 'dist': f32(r.uniform(-200, 200)), 'off0': 1, 'off1': 1 + len(a)}
        node['contents'] = node_or(a) | node_or(b)
        return [node] + a + b

    def node_or(tree):
        v = 0
        for n in tree:
            v |= n['contents']
        return v

    def emit_tree(tree):
        base_index = st['nd']
        for k, n in enumerate(tree):
            off = ND_OFF + (base_index + k) * 20
            if n['count'] > 0:
                struct.pack_into('<BxhI', img, off, n['axis'], n['count'], n['contents'])
                struct.pack_into('<I', img, off + 8, CLIP + LB_OFF + st['lb'] * 2)
                for bid in n['brushes']:
                    struct.pack_into('<H', img, LB_OFF + st['lb'] * 2, bid)
                    st['lb'] += 1
            else:
                struct.pack_into('<BxhIffHH', img, off, n['axis'], n['count'], n['contents'], n['dist'], 0.0, n['off0'], n['off1'])
        st['nd'] += len(tree)
        return base_index

    leaves = []
    for model in range(nmodels):
        tree = gen_tree(3)
        base_index = emit_tree(tree)
        # bounds: every brush of the tree (read back from the image) grown by 20; a model in eight gets a too-small leaf
        mins, maxs = [1e9] * 3, [-1e9] * 3
        for b in range(st['br']):
            bv = struct.unpack_from('<3f', img, BR_OFF + b * 96)
            bx = struct.unpack_from('<3f', img, BR_OFF + b * 96 + 16)
            for i in range(3):
                mins[i] = min(mins[i], bv[i])
                maxs[i] = max(maxs[i], bx[i])
        grow = -40.0 if r.below(8) == 0 else 20.0
        mins = [f32(v - grow) for v in mins]
        maxs = [f32(v + grow) for v in maxs]
        terrain = r.choice([0, 0, 0, 0x10000])
        co = CM_OFF + model * 76
        struct.pack_into('<3f3ff', img, co, *mins, *maxs, 100.0)
        struct.pack_into('<I', img, co + 28, 0)
        struct.pack_into('<HHII3f3fiH', img, co + 32, 0, 0, tree[0]['contents'], terrain, *mins, *maxs, base_index, 0)
        leaves.append((mins, maxs))
    if bsp:
        BN_OFF, BP_OFF, LF_OFF = 0x340, 0x3c0, 0x500
        nodes_n, leaves_n = [0], [0]

        def gen_bsp(depth, root=False):
            if not root and (depth == 0 or r.below(6) == 0):
                br0 = st['br']
                tree = gen_tree(2)
                base = emit_tree(tree)
                mins, maxs = [1e9] * 3, [-1e9] * 3
                for b in range(br0, st['br']):
                    bv = struct.unpack_from('<3f', img, BR_OFF + b * 96)
                    bx = struct.unpack_from('<3f', img, BR_OFF + b * 96 + 16)
                    for i in range(3):
                        mins[i] = min(mins[i], bv[i])
                        maxs[i] = max(maxs[i], bx[i])
                grow = -30.0 if r.below(8) == 0 else 20.0
                li = leaves_n[0]
                leaves_n[0] += 1
                struct.pack_into('<HHII3f3fiH', img, LF_OFF + li * 44, 0, 0, tree[0]['contents'], r.choice([0, 0, 0x10000]),
                                 *[f32(v - grow) for v in mins], *[f32(v + grow) for v in maxs], base, 0)
                return -1 - li
            ni = nodes_n[0]
            nodes_n[0] += 1
            typ = r.below(5)
            if typ < 3:
                nrm = [0.0, 0.0, 0.0]
                nrm[typ] = 1.0
            else:
                nrm = [r.uniform(-1, 1) for _ in range(3)]
                ln = (nrm[0] ** 2 + nrm[1] ** 2 + nrm[2] ** 2) ** 0.5 or 1.0
                nrm = [f32(v / ln) for v in nrm]
            struct.pack_into('<3ffB', img, BP_OFF + ni * 20, nrm[0], nrm[1], nrm[2], f32(r.uniform(-250, 250)), typ if typ < 3 else 3)
            c0 = gen_bsp(depth - 1)
            c1 = gen_bsp(depth - 1)
            struct.pack_into('<Ihh', img, BN_OFF + ni * 8, CLIP + BP_OFF + ni * 20, c0, c1)
            return ni
        gen_bsp(3, True)
        struct.pack_into('<I', img, 92, nodes_n[0])
        struct.pack_into('<I', img, 96, CLIP + BN_OFF)
        struct.pack_into('<I', img, 100, leaves_n[0])
        struct.pack_into('<I', img, 104, CLIP + LF_OFF)
    struct.pack_into('<I', img, 144, nmodels)
    struct.pack_into('<I', img, 148, CLIP + CM_OFF)
    struct.pack_into('<I', img, 8 + 28, CLIP + ND_OFF)
    struct.pack_into('<I', img, 8 + 60, CLIP + BR_OFF)
    case.put(CLIP, img)
    return leaves


def gen_paths(case, nnodes):
    """A GameWorldMp blob at PATHBLOB: nnodes pathnodes (0x90 bytes at +0x100) and a kd node tree over them."""
    r = case.rng
    img = bytearray(PATHBLOB_SIZE)
    NODES, TREE, LISTS = 0x100, 0xc000, 0xe000
    pos = []
    for i in range(nnodes):
        o = NODES + i * 0x90
        org = [f32(r.uniform(-400, 400)), f32(r.uniform(-400, 400)), f32(r.uniform(-120, 120))]
        pos.append(org)
        struct.pack_into('<II', img, o, r.choice([1, 1, 2, 3, 6, 10, 16, 19, 20]), r.choice([0, 0, 0, 1, 2, 4, 0x40, 0x1000]))
        struct.pack_into('<3f', img, o + 0x18, *org)
        ang = r.uniform(-3.14159, 3.14159)
        import math
        struct.pack_into('<2f', img, o + 0x28, f32(math.cos(ang)), f32(math.sin(ang)))
        struct.pack_into('<H', img, o + 0x68, r.choice([0, 0, 2, 5]))
    st = {'t': 0, 'l': 0}

    def build(idx, depth):
        ti = st['t']
        st['t'] += 1
        if len(idx) <= 3 or depth > 6:
            struct.pack_into('<ifiI', img, TREE + ti * 16, -1, 0.0, len(idx), PATHBLOB + LISTS + st['l'] * 2)
            for k in idx:
                struct.pack_into('<H', img, LISTS + st['l'] * 2, k)
                st['l'] += 1
            return ti
        axis = r.below(3)
        idx = sorted(idx, key=lambda k: pos[k][axis])
        mid = len(idx) // 2
        dist = pos[idx[mid]][axis]
        a = build(idx[:mid], depth + 1)
        b = build(idx[mid:], depth + 1)
        struct.pack_into('<ifII', img, TREE + ti * 16, axis, dist, PATHBLOB + TREE + a * 16, PATHBLOB + TREE + b * 16)
        return ti
    build(list(range(nnodes)), 0)
    # GameWorldMp { name; PathData path } with nodeCount, originalNodeCount, nodes (+8), nodeTree (+36)
    struct.pack_into('<II', img, 4, nnodes, nnodes)
    struct.pack_into('<I', img, 4 + 8, PATHBLOB + NODES)
    struct.pack_into('<I', img, 4 + 36, PATHBLOB + TREE)
    case.put(PATHBLOB, img)
    return pos


def ent_set_op(case, ent, svflags=0, bmodel=0, index=0, kind=0, contents=0, handler=0, etype=0,
               mins=(0.0, 0.0, 0.0), maxs=(0.0, 0.0, 0.0), origin=(0.0, 0.0, 0.0), angles=(0.0, 0.0, 0.0),
               absmin=None, absmax=None):
    absmin = absmin or [f32(origin[i] + mins[i]) for i in range(3)]
    absmax = absmax or [f32(origin[i] + maxs[i]) for i in range(3)]
    case.ops.append(('ent_set', [ent, svflags, bmodel, index, kind, contents, handler, etype]
                     + [float(v) for v in (*mins, *maxs, *origin, *angles, *absmin, *absmax)]))


def build_cases():
    """The generated scenarios (deterministic)."""
    cases = []

    def new(name, seed, **kw):
        c = Case(name, seed)
        gen_state(c, **kw)
        cases.append(c)
        return c

    # --- sorts over tie-heavy spawn points (all sizes around the insertion / heap thresholds) ---
    for k, n in enumerate((1, 2, 5, 31, 32, 33, 40, 61, 100, 150, 199)):
        c = new('sort_points_%d' % n, 100 + k, npoints=n)
        c.ops.append(('sort_points', [n]))
    # --- full SortPoints (ids + lastSpawnPointId) ---
    for k in range(3):
        c = new('sortpoints_fn_%d' % k, 200 + k, npoints=30 + 40 * k)
        c.ops.append(('sortpoints_fn', []))
    # --- cosf sweep ---
    c = new('cosf', 300)
    rng = Lcg(5)
    vals = [0.0, 1.0, -1.0, 0.5, 45.0 * 0.017453292, 90.0 * 0.017453292, 180.0 * 0.017453292, 360.0 * 0.017453292, 1e-5, -1e-5, 1e-30, 8000.0, -8000.0, 100.0]
    for _ in range(400):
        vals.append(f32(rng.uniform(-12.0, 12.0)))
    for v in vals:
        c.ops.append(('cosf', [f32(v)]))
    # --- base weights ---
    for k in range(6):
        c = new('base_%d' % k, 400 + k, npoints=25 + 5 * k)
        c.ops.append(('clear_base', [c.rng.choice([0, 3, 1 << 2, 0x1ff])]))
        for j in range(3):
            c.ops.append(('set_base', [c.rng.choice([0, 1, 2, 6, 0x1fe]), f32(c.rng.uniform(-500, 500)), f32(c.rng.uniform(-500, 500)),
                                       f32(c.rng.uniform(0, 100)), f32(c.rng.choice([15.0, 45.0, 90.0, 180.0, 0.0])), f32(c.rng.choice([10.0, 50.0, -5.0]))]))
    # --- sorts of the influencer pointer list and of the score indices ---
    for k, n in enumerate((2, 7, 33, 80, 150)):
        cnt = min(n, 120)
        c = new('sort_influencers_%d' % n, 500 + k, npoints=10, ninfl=cnt)
        rr = c.rng
        base_a = SS + 0x182f4
        ptrs = [SS + 0xf274 + i * 0x88 for i in range(cnt)]
        for i in range(cnt - 1, 0, -1):
            j = rr.below(i + 1)
            ptrs[i], ptrs[j] = ptrs[j], ptrs[i]
        c.put(base_a, struct.pack('<%dI' % cnt, *ptrs))
        # ties: copy the bounds of every third influencer to its neighbour
        for i in range(0, cnt - 1, 3):
            src = SS + 0xf274 + i * 0x88 + 0x24
            dst = SS + 0xf274 + (i + 1) * 0x88 + 0x24
            c.put(dst, c.mem[src] if src in c.mem else bytes(4))
        c.ops.append(('sort_influencers', [cnt]))
    for k, n in enumerate((3, 20, 33, 90, 150)):
        c = new('sort_scores_%d' % n, 600 + k, npoints=max(n, 5))
        rr = c.rng
        team = rr.below(9)
        idx = list(range(n))
        for i in range(n - 1, 0, -1):
            j = rr.below(i + 1)
            idx[i], idx[j] = idx[j], idx[i]
        c.put(SS + team * 0x328, struct.pack('<%dI' % n, *idx))
        c.put(SS + team * 0x328 + 0x320, struct.pack('<I', n))
        c.ops.append(('sort_scores', [team, n]))
    # --- update_player: the whole selection (culling off / on, with and without a player) ---
    for k in range(24):
        culling = bool(k % 3 == 2)
        c = new('update_%d' % k, 700 + k, npoints=15 + (k * 7) % 80, ninfl=4 + (k * 5) % 40, culling=culling)
        rr = c.rng
        for _ in range(3):
            ent = rr.choice([0, 1, 2, -1])
            c.ops.append(('update_player', [ent, 1 + rr.below(2), 1 + rr.below(2), 0, rr.choice([0, 0, 1])]))
    # --- the influencer API from SpawnSystem_Init: presets, add, remove, frame update ---
    for k in range(10):
        c = new('influencers_%d' % k, 800 + k, npoints=12)
        rr = c.rng
        c.ops.append(('init', [0]))
        c.ops.append(('init', [k & 1]))
        for j in range(30):
            kind = rr.below(4)
            desc = rr.choice(['', 'a', 'player_spawn', 'x' * 40])
            if kind < 3:
                c.ops.append(('add_sphere', [rr.choice([0, 1, 6, 7]), f32(rr.uniform(-500, 500)), f32(rr.uniform(-500, 500)), f32(rr.uniform(0, 80)),
                                             f32(rr.choice([100.0, 250.0, 400.0])), f32(rr.choice([10.0, -30.0, -20000.0, 50.0])), rr.below(5),
                                             rr.choice([0, 0, 6, 0x1ff]), 0x3ff, rr.choice([0, 0, 5000]), desc]))
            else:
                c.ops.append(('add_cylinder', [rr.choice([0, 6]), f32(rr.uniform(-500, 500)), f32(rr.uniform(-500, 500)), f32(rr.uniform(0, 80)),
                                               1.0, 0.0, 0.0, 0.0, 0.0, 1.0, f32(rr.choice([100.0, 200.0])), f32(rr.choice([80.0, 160.0])),
                                               f32(rr.choice([20.0, -40.0])), rr.below(5), rr.choice([0, 0x1ff]), 0x3ff, rr.choice([0, 3000]), desc]))
            if rr.below(5) == 0:
                c.ops.append(('remove_sorted', [rr.below(10)]))
        c.ops.append(('run_frame', []))
    # --- entity-bound cylinders: axis / length / per-frame update / entity release ---
    for k in range(16):
        c = new('cyl_%d' % k, 1000 + k, npoints=8, ninfl=14, etypes=[1, 1, 4, 0xc, 0x10, 6, 1], sight=bool(k % 4 == 3), bound=1 + k % 3)
        rr = c.rng
        for i in range(14):
            c.ops.append(('cyl_axis', [i]))
        c.ops.append(('run_frame', []))
        for e in range(6):
            if rr.below(2):
                c.ops.append(('clear_entity', [rr.below(6)]))
        c.ops.append(('run_frame', []))
    # --- damage bookkeeping (bad spawns, influencer disabling) ---
    for k in range(12):
        c = new('damage_%d' % k, 1100 + k, npoints=6, ninfl=10, clientdata=True)
        rr = c.rng
        for _ in range(8):
            v = rr.below(5)
            a = rr.choice([-1, 0, 1, 2, 3, 4])
            c.ops.append(('damage', [v, a, rr.below(4)]))
    # --- the world sector tree: link / relink / unlink and area queries over random boxes ---
    for k in range(10):
        c = new('sectors_%d' % k, 1200 + k, npoints=0)
        rr = c.rng
        wx = rr.choice([2000.0, 4000.0, 8000.0])
        c.ops.append(('cw_clear', [-wx, -wx, -300.0, wx, wx * rr.choice([0.5, 1.0, 2.0]), 900.0]))
        linked = []
        for step in range(220):
            r = rr.below(10)
            if r < 6 or not linked:
                num = rr.below(60)
                size = rr.choice([0.0, 8.0, 40.0, 200.0, 1500.0, 6000.0])
                cx, cy, cz = f32(rr.uniform(-wx, wx)), f32(rr.uniform(-wx, wx)), f32(rr.uniform(-100, 600))
                half = [f32(rr.uniform(0, size) + (1.0 if rr.below(2) else 0.0)) for _ in range(3)]
                contents = rr.choice([0x1, 0x2, 0x4, 0x400000, 0x40000000, 0x2000000, 0x8, 0x405c0008])
                leaf = rr.choice([contents, contents | 0x10, 0x40000, contents])
                c.ops.append(('cw_link', [num, contents, leaf, f32(cx - half[0]), f32(cy - half[1]), f32(cz - half[2]),
                                          f32(cx + half[0]), f32(cy + half[1]), f32(cz + half[2])]))
                linked.append(num)
            elif r < 8:
                c.ops.append(('cw_unlink', [linked.pop(rr.below(len(linked)))]))
            else:
                qx, qy = f32(rr.uniform(-wx, wx)), f32(rr.uniform(-wx, wx))
                ext = rr.choice([10.0, 100.0, 800.0, 5000.0, 20000.0])
                c.ops.append(('cw_area', [f32(qx - ext), f32(qy - ext), -400.0, f32(qx + ext), f32(qy + ext), 1000.0,
                                          rr.choice([0x1, 0x400000, 0x2800000, -1, 0x40000000, 0x4]), rr.choice([5, 0x400])]))
    # --- add_point ---
    for k in range(4):
        c = new('add_point_%d' % k, 900 + k, npoints=0)
        rr = c.rng
        for _ in range(24):
            c.ops.append(('add_point', [rr.below(9), rr.below(16)]))
        c.ops.append(('sortpoints_fn', []))
    # --- SV_EntityContact: boxes against brush models, temp boxes, actor / vehicle cylinders and trigger_boxes ---
    for k in range(8):
        c = new('contact_%d' % k, 1500 + k, npoints=0)
        rr = c.rng
        leaves = gen_clip(c, 4)
        for step in range(160):
            ent = 8 + rr.below(8)
            what = rr.below(10)
            origin = [f32(rr.uniform(-300, 300)), f32(rr.uniform(-300, 300)), f32(rr.uniform(-100, 200))]
            half = [f32(rr.uniform(4, 60)), f32(rr.uniform(4, 60)), f32(rr.uniform(4, 60))]
            if what < 5:
                model = 1 + rr.below(3)
                ent_set_op(c, ent, 0, 1, model, rr.choice([0, 0, 2, 3]), rr.choice([0x1, 0x40000000, 0x405c0008]), 0, 0,
                           mins=leaves[model][0], maxs=leaves[model][1], origin=origin)
            elif what < 7:
                cm = [f32(rr.uniform(-60, 60)), f32(rr.uniform(-60, 60)), f32(rr.uniform(-60, 60))]
                ent_set_op(c, ent, 0, 0, 0, 0, rr.choice([0x1, 0x400000, 0x40000000, 0x0]), 0, 0,
                           mins=[f32(-half[0]), f32(-half[1]), f32(-half[2])], maxs=half, origin=origin)
            elif what < 8:
                ent_set_op(c, ent, rr.choice([0x20, 0x40]), 0, 0, 0, 0x1, 0, 0,
                           mins=[f32(-half[0]), f32(-half[1]), f32(-half[2])], maxs=half, origin=origin)
            else:
                ent_set_op(c, ent, 0, 0, 0, 1, 0x1, 0, 0, mins=[f32(-half[0]), f32(-half[1]), f32(-half[2])], maxs=half, origin=origin,
                           angles=[f32(rr.choice([0.0, 30.0, 90.0, rr.uniform(-180, 180)])), f32(rr.choice([0.0, 45.0, rr.uniform(-180, 180)])), f32(rr.choice([0.0, rr.uniform(-180, 180)]))])
            for _ in range(5):
                cx = [f32(origin[i] + rr.uniform(-150, 150)) for i in range(3)]
                bh = [f32(rr.choice([0.5, 8.0, 15.0, 36.0, 120.0, rr.uniform(1, 80)])) for _ in range(3)]
                c.ops.append(('contact', [ent] + [f32(cx[i] - bh[i]) for i in range(3)] + [f32(cx[i] + bh[i]) for i in range(3)]))
        c.ops.append(('class_reset', []))
    # --- the point sight trace (CM_SightTracePoint, SV_SightTracePoint) over a random BSP ---
    for k in range(10):
        c = new('sight_%d' % k, 1800 + k, npoints=0)
        rr = c.rng
        gen_clip(c, 1, bsp=True)
        masks = [0xffffffff, 0xffffffff, 0x807821, 0x1, 0x40001, 0x2]
        hit = -1
        for step in range(200):
            a = [f32(rr.uniform(-200, 200)), f32(rr.uniform(-200, 200)), f32(rr.uniform(-100, 100))]
            b = [f32(a[i] + rr.choice([0.0, rr.uniform(-500, 500), rr.uniform(-500, 500), rr.uniform(-60, 60)])) for i in range(3)]
            op = rr.choice(['sight', 'sight', 'sight_full'])
            c.ops.append((op, [rr.choice([hit, 0, -1, rr.below(40)]), *a, *b, rr.choice(masks)]))
        c.ops.append(('class_reset', []))
    # --- Path_NodesInCylinder and Path_NearestNodeNotCrossPlanes over a random node set and BSP ---
    for k in range(10):
        c = new('paths_%d' % k, 1900 + k, npoints=0)
        rr = c.rng
        gen_clip(c, 1, bsp=True)
        npos = gen_paths(c, rr.choice([0, 5, 40, 120, 300]) if k > 1 else (40 + k * 60))
        c.ops.append(('cw_clear', [-2000.0, -2000.0, -500.0, 2000.0, 2000.0, 1000.0]))
        for step in range(60):
            o = [f32(rr.uniform(-450, 450)), f32(rr.uniform(-450, 450)), f32(rr.uniform(-100, 100))]
            if npos and rr.below(10) < 8:
                base_p = npos[rr.below(len(npos))]
                o = [f32(base_p[0] + rr.uniform(-60, 60)), f32(base_p[1] + rr.uniform(-60, 60)), f32(base_p[2] + rr.uniform(-40, 70))]
            tf = rr.choice([0xffffffff, 0xfffffffe, 0x1f, 0x4a, 0x100004])
            md = f32(rr.choice([100.0, 192.0, 256.0, rr.uniform(50, 600)]))
            sf = rr.choice([0, 0, 0, 1, 2, 4])
            c.ops.append(('nodes_cyl', [*o, rr.below(2), f32(rr.uniform(-1, 1)), f32(rr.uniform(-1, 1)), md,
                                         f32(rr.choice([184.0, 50.0, 400.0])), rr.choice([0x40, 0x400, 5]), tf, sf, rr.below(2)]))
            np_ = rr.choice([0, 0, 0, 1, 3])
            pl = []
            for _ in range(np_):
                a = rr.uniform(0, 6.28)
                import math
                pl += [f32(math.cos(a)), f32(math.sin(a)), f32(rr.uniform(-300, 300))]
            c.ops.append(('nearest_node', [*o, tf, md, rr.below(2), 0x3ff, rr.choice([0.0, 0.0, 18.0, 25.0]), rr.choice([0.0, 0.0, 60.0]),
                                            sf if sf != 0x200000 else 0, rr.choice([0x40, 0x400]), np_, *pl]))
        c.ops.append(('class_reset', []))
    # --- BG_EvaluateTrajectory ---
    c = new('trajectory', 2000, npoints=0)
    rr = c.rng
    c.dvars['bg_gravity'] = (FLOAT, 800.0)
    c.dvars['bg_lowGravity'] = (FLOAT, 300.0)
    c.dvars['bg_moonGravity'] = (FLOAT, 100.0)
    for step in range(600):
        typ = rr.choice([3, 4, 6, 7, 8, 9, 0xb, 0xc, 0xd, 0xf])
        dur = rr.choice([0, 100, 1000, 2500, 33333])
        base_v = [f32(rr.uniform(-500, 500)) for _ in range(3)]
        delta_v = [f32(rr.choice([0.0, rr.uniform(-300, 300), 100.0])) for _ in range(3)]
        t0 = rr.below(100000)
        c.ops.append(('traj', [typ, t0, dur, t0 + rr.choice([-500, 0, 1, 77, 1000, 5000, 100000]), *base_v, *delta_v]))
    # --- BG_PlayerTouchesItem (the stationary trajectory types) ---
    c = new('touches_item', 1600, npoints=0)
    rr = c.rng
    for step in range(200):
        ent = 8 + rr.below(8)
        ox, oy, oz = f32(rr.uniform(-100, 100)), f32(rr.uniform(-100, 100)), f32(rr.uniform(-100, 100))
        c.ops.append(('client_set', [0, 0, 0, ox, oy, oz]))
        c.ops.append(('item_set', [ent, rr.choice([0, 1, 10, 14]), f32(ox + rr.choice([0.0, 35.9, 36.0, 36.1, -36.0, -36.1, rr.uniform(-50, 50)])),
                                   f32(oy + rr.choice([0.0, 36.0, -36.0, rr.uniform(-50, 50)])), f32(oz + rr.choice([0.0, 18.0, 18.1, -88.0, -88.1, rr.uniform(-100, 40)]))]))
        c.ops.append(('touches_item', [0, ent, 100000]))
    # --- G_DoTouchTriggers and G_TouchEnts: the callbacks that fire, in order ---
    for k in range(10):
        c = new('touch_%d' % k, 1700 + k, npoints=0)
        rr = c.rng
        leaves = gen_clip(c, 4)
        for rep_i in range(6):
            wx = 1200.0
            c.ops.append(('cw_clear', [-wx, -wx, -300.0, wx, wx, 900.0]))
            # the toucher: a client (with / without a sentient, or in a vehicle) or a plain entity
            toucher = rr.below(6)
            tkind = rr.below(5)
            origin = [f32(rr.uniform(-200, 200)), f32(rr.uniform(-200, 200)), f32(rr.uniform(0, 60))]
            pmtype = rr.choice([0, 0, 0, 1, 7, 8, 9, 2, 5, 11])
            half = [15.0, 15.0, 36.0]
            ent_set_op(c, toucher, 0, 0, 0, 0, 0, rr.choice([0, 14, 4, 1]), 1, mins=[-15.0, -15.0, 0.0], maxs=[15.0, 15.0, 70.0], origin=origin)
            c.ops.append(('client_set', [toucher, pmtype, toucher, f32(origin[0] + rr.uniform(-20, 20)), f32(origin[1] + rr.uniform(-20, 20)), origin[2]]))
            sentient = T_ENT(50 + toucher) if tkind in (2, 3) else 0
            actor = T_ENT(56) if tkind == 3 else 0
            vehicle = T_ENT(57) if tkind == 4 else 0
            c.ops.append(('poke32', [T_ENT(toucher) + 0x154, (CL0 + toucher * CL_STRIDE) if tkind in (1, 2, 4) else 0]))      # gentity_t.client
            c.ops.append(('poke32', [T_ENT(50 + toucher) + 4, rr.below(4)]))       # sentient->eTeam
            c.ops.append(('ent_ptrs', [toucher, actor, sentient, vehicle, 0, 0, 0]))
            c.ops.append(('cw_link', [toucher, 0x40000000 if sentient else 0x400000, 0] + [f32(origin[i] + v) for i, v in enumerate((-15.0, -15.0, 0.0))]
                          + [f32(origin[i] + v) for i, v in enumerate((15.0, 15.0, 70.0))]))
            # the candidates: brush models, temp boxes, trigger_boxes, items, cylinders
            for ent in range(8, 8 + 3 + rr.below(10)):
                what = rr.below(8)
                corg = [f32(origin[0] + rr.uniform(-120, 120)), f32(origin[1] + rr.uniform(-120, 120)), f32(origin[2] + rr.uniform(-40, 60))]
                handler = rr.choice([0, 0, 4, 4, 6, 19, 25, 1, 10, 14])
                contents = rr.choice([0x40000000, 0x400000, 0x40000000, 0x8])
                if what < 3:
                    model = 1 + rr.below(3)
                    mn, mx = leaves[model]
                    ent_set_op(c, ent, 0, 1, model, rr.choice([0, 0, 2, 4, 5]), contents, handler, 0, mins=mn, maxs=mx, origin=corg)
                elif what < 5:
                    hh = [f32(rr.uniform(5, 50)) for _ in range(3)]
                    ent_set_op(c, ent, 0, 0, 0, rr.choice([0, 0, 3]), contents, handler, 0, mins=[-hh[0], -hh[1], -hh[2]], maxs=hh, origin=corg)
                elif what < 6:
                    hh = [f32(rr.uniform(10, 80)) for _ in range(3)]
                    kind = rr.choice([1, 2, 3, 4, 5])
                    # only a trigger_box is oriented (a rotated collision model is a trap in the port)
                    ang = [f32(rr.choice([0.0, 20.0, rr.uniform(-180, 180)])), f32(rr.choice([0.0, 70.0, rr.uniform(-180, 180)])), 0.0] if kind == 1 else [0.0, 0.0, 0.0]
                    ent_set_op(c, ent, 0, 0, 0, kind, contents, handler, 0, mins=[-hh[0], -hh[1], -hh[2]], maxs=hh, origin=corg, angles=ang)
                elif what < 7:
                    ent_set_op(c, ent, 0, 0, 0, 0, contents, handler, 3, mins=[-10.0, -10.0, 0.0], maxs=[10.0, 10.0, 10.0], origin=corg)
                    c.ops.append(('item_set', [ent, rr.choice([0, 1, 10, 14]), f32(origin[0] + rr.uniform(-60, 60)), f32(origin[1] + rr.uniform(-60, 60)), f32(origin[2] + rr.uniform(-110, 40))]))
                else:
                    hh = [f32(rr.uniform(10, 60)) for _ in range(3)]
                    ent_set_op(c, ent, rr.choice([0x20, 0x40]), 0, 0, 0, contents, handler, 0, mins=[-hh[0], -hh[1], -hh[2]], maxs=hh, origin=corg)
                c.ops.append(('ent_ptrs', [ent, 0, 0, 0, rr.below(2), rr.below(4), (1 << toucher) if rr.below(5) == 0 else 0]))
                ca = [f32(corg[i] + v) for i, v in enumerate((-120.0, -120.0, -120.0))]
                cb = [f32(corg[i] + v) for i, v in enumerate((120.0, 120.0, 120.0))]
                c.ops.append(('cw_link', [ent, contents, contents] + ca + cb))
            c.ops.append(('touch_run', [toucher]))
            lst = [8 + rr.below(10) for _ in range(rr.below(8))]
            c.ops.append(('touch_ents', [toucher] + lst))
        c.ops.append(('class_reset', []))
    return cases


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    ap.add_argument('--out', default=os.path.join(HERE, 'SpawnOracle'))
    ap.add_argument('--only', default='')
    ap.add_argument('--dump', action='store_true', help='also write <case>.final (the spawnSystem block after the run) for diffing')
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    os.makedirs(a.out, exist_ok=True)
    orc = Oracle()
    for case in build_cases():
        if a.only and a.only not in case.name:
            continue
        orc.load(case)
        results = []
        for name, args in case.ops:
            try:
                results.append(orc.run_op(name, args))
                if os.environ.get('SPAWN_TRACE') == case.name:
                    print('trace', name, args, [orc.read(SS + 0xf274 + i * 0x88 + 0x84, 4).hex() for i in range(8)])
            except Exception as ex:
                from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP
                eip = orc.uc.reg_read(UC_X86_REG_EIP)
                print('FAULT in', case.name, name, args, 'eip=%08x' % eip, ex)
                raise
        snaps = orc.snapshot()
        if a.dump:
            with open(os.path.join(a.out, case.name + '.final'), 'wb') as f:
                f.write(orc.read(SS, SS_SIZE))
        with open(os.path.join(a.out, case.name + '.case'), 'wb') as f:
            f.write(encode(case, results, snaps))
        print(case.name, len(case.ops), 'ops', [None if r is None else (r if not isinstance(r, float) else round(r, 6)) for r in results[:4]])


if __name__ == '__main__':
    main()
