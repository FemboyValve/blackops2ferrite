"""Weapon-enabled movement against the retail CLIENT image (E:\\GudStuff\\t6mp.exe, SHA-256 7abd1a53...a8752): the isolated routines
are run in unicorn (no game, no retail launch) over randomised player states, usercmds, weapon definitions, attachments, perks and
sessions, and the results are written to Data/weaponmovement.json.gz, replayed by Tests/WeaponMovementTests.cs against
T6Footsteps.GetMaxSpeed / T6Footsteps.CalcBob / T6PmoveWalk.CmdScaleWalk / T6PmoveWalk.CmdScaleForStance.

t6mp counterparts (read from the disassembly, register conventions in brackets):
  PM_GetMaxSpeed        0x009446f0  [eax pm; stack walking, sprinting; xmm0]   (server 0x0084c9b0)
  PM_CmdScale_Walk      0x00944170  [ecx pm, eax cmd = pm+4; xmm0]            (server 0x00848820)
  PM_CmdScaleForStance  0x00943e60  [edi pm; xmm0]                            (server 0x008473c0)
  BG_CalcBob            0x009426e0  [eax pm, edi pml, esi old; stack bobmove; eax]  (server 0x0084cda0)
  PM_GetMoveSpeedScale  0x009408f0  [esi weapDef; stack pm; xmm0]             (server 0x00846c00)
  BG_GetADSMoveSpeedScale 0x004d3fe0 [stack weaponData; ST0]
  BG_GetWeaponAttachments 0x004a80b0, BG_WeaponHasPerk 0x00449d90, BG_GetViewmodelWeaponIndex 0x00625770,
  BG_IsUseAsMeleeWeapon 0x005ecac0 (reached through the viewmodel weapon).
Memory the routines read: bg_weaponVariantDefs 0x0326dd88 (variant +8 weapDef, +0x18 attachments, +0x248 perks), the default
attachment pointer 0x0326e994, sSessionModeState 0x02562ac4, and the dvars player_strafeSpeedScale 0x0324f9bc, player_backSpeedScale
0x0324f8bc, player_standingViewHeight 0x0324f824, player_zombieSprintSpeedScale 0x0324d6d0, player_zombieSpeedScale 0x0324f984.

The script also mirrors the C# logic in Python (numpy float32) and refuses to write the data unless the mirror agrees with the
retail routines on every case, so a transcription error in the port's formulas shows up here before the C# replay.
"""
import gzip
import hashlib
import json
import math
import os
import random
import struct
import sys

import numpy as np

os.environ.setdefault('T6MP_EXE', r'E:\GudStuff\t6mp.exe')
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, '..', 'ViewOracle'))
from t6mp_image import T6mpImage  # noqa: E402
from unicorn.x86_const import UC_X86_REG_XMM0  # noqa: E402

SHA256 = '7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752'
F32 = np.float32

GET_MAX_SPEED, CMD_SCALE_WALK, CMD_SCALE_STANCE, CALC_BOB = 0x009446f0, 0x00944170, 0x00943e60, 0x009426e0
VARIANT_TABLE, DEFAULT_ATTACHMENT, SESSION = 0x0326dd88, 0x0326e994, 0x02562ac4
DV_STRAFE, DV_BACK, DV_STANDING, DV_ZM_SPRINT, DV_ZM_SPEED = 0x0324f9bc, 0x0324f8bc, 0x0324f824, 0x0324d6d0, 0x0324f984

PS_SIZE = 0x700
SPRINT, ADS, PRONE, DIVE = 0x8000, 0x40, 0x1, 0x200000
NAN = struct.unpack('<f', struct.pack('<I', 0x7fc00000))[0]


def fb(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def bf(b):
    return struct.unpack('<f', struct.pack('<I', b))[0]


class Cases:
    def __init__(self, seed):
        self.rng = random.Random(seed)

    def pick(self, *values):
        return self.rng.choice(values)

    def chance(self, p):
        return self.rng.random() < p


class WeaponPool:
    """The weapons and attachments the cases draw from; written into the image and into the JSON header."""

    def __init__(self, c):
        floats_move = [0.0, -0.5, NAN, 0.5, 0.8, 0.9, 0.95, 1.0, 1.0, 1.05, 1.1, 1.1, 1.2, 1.5, 1e-40, bf(0x3f8ccccc), bf(0x3f8ccccd), bf(0x3f8cccce)]
        floats_ads = [0.0, -1.0, 0.3, 0.5, 0.6, 0.8, 0.85, 1.0, 1.0, NAN, 1.4]
        self.weapons = {}
        for idx in range(0, 13):
            self.weapons[idx] = dict(
                move=c.pick(*floats_move), ads=c.pick(*floats_ads),
                bayonet=c.chance(0.15), melee=c.chance(0.15),
                perks0=c.rng.getrandbits(32) if c.chance(0.4) else 0,
                perks1=c.pick(0, 0, 0, 1 << 5, 1 << 10, (1 << 5) | (1 << 10), c.rng.getrandbits(32)),
                ducked=c.pick(0.0, 0.5, 1.0, 1.2), sprint=c.pick(1.0, 1.0, 0.8, 1.3, 0.0), dtp=c.pick(1.0, 0.5, 2.0, 0.75))
        # variant->attachments[index]: 1..6 are attachments, 7..63 are NULL. Cases also select NULL entries behind nonzero indices.
        self.attachments = {}
        for idx in range(1, 7):
            self.attachments[idx] = dict(
                ads=c.pick(1.0, 1.0, 0.9, 0.8, 0.7, 0.5, 1.3, 0.0, NAN, bf(0x3f800001)),
                perks0=c.rng.getrandbits(32) if c.chance(0.3) else 0,
                perks1=c.pick(0, 0, 1 << 5, 1 << 10, (1 << 5) | (1 << 10), c.rng.getrandbits(32)),
                melee=c.chance(0.2))
        self.default_ads = 1.0

    def write(self, t):
        t.uc.mem_write(VARIANT_TABLE, b'\0' * 4 * 256)
        att_ptr = {}
        for idx, a in self.attachments.items():
            p = t.alloc(0x120)
            t.write(p + 0x30, bytes([1 if a['melee'] else 0]))
            t.wf(p + 0x9c, a['ads'])
            t.w32(p + 0xfc, a['perks0'])
            t.w32(p + 0x100, a['perks1'])
            att_ptr[idx] = p
        default = t.alloc(0x120)
        t.wf(default + 0x9c, self.default_ads)
        t.w32(DEFAULT_ATTACHMENT, default)
        for idx, w in self.weapons.items():
            def_ = t.alloc(0x980)
            t.w32(def_ + 0x1c, 0)
            t.w32(def_ + 0x64, 0)
            t.write(def_ + 0x578, b'\0')
            t.wf(def_ + 0x588, w['move'])
            t.wf(def_ + 0x58c, w['ads'])
            t.wf(def_ + 0x278, w['ducked'])
            t.wf(def_ + 0x29c, w['sprint'])
            t.wf(def_ + 0x2f0, w['dtp'])
            t.write(def_ + 0x64e, bytes([1 if w['bayonet'] else 0]))
            t.write(def_ + 0x750, bytes([1 if w['melee'] else 0]))
            table = t.alloc(64 * 4)
            for i, p in att_ptr.items():
                t.w32(table + i * 4, p)
            variant = t.alloc(0x300)
            t.w32(variant + 8, def_)
            t.w32(variant + 0x18, table)
            t.w32(variant + 0x248, w['perks0'])
            t.w32(variant + 0x24c, w['perks1'])
            t.w32(VARIANT_TABLE + idx * 4, variant)

    def header(self):
        return dict(
            weapons=[[i, fb(w['move']), fb(w['ads']), int(w['bayonet']), int(w['melee']), w['perks0'], w['perks1'],
                      fb(w['ducked']), fb(w['sprint']), fb(w['dtp'])] for i, w in self.weapons.items()],
            attachments=[[i, fb(a['ads']), a['perks0'], a['perks1'], int(a['melee'])] for i, a in self.attachments.items()],
            defaultAttachmentAds=fb(self.default_ads))


def random_case(c, pool):
    weapon_idx = c.pick(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 1, 2, 3, 4, 5, 6)
    atts = [0, 0, 0]
    if weapon_idx and c.chance(0.6):
        for slot in range(3):
            atts[slot] = c.pick(0, 1, 2, 3, 4, 5, 6, 7, 8, 9) if c.chance(0.7) else 0
    wd = weapon_idx | (atts[0] << 8) | (atts[1] << 14) | (atts[2] << 20)
    if c.chance(0.04):
        wd |= c.pick(0x40000000, 0x80000000)    # high bits: not part of the index or attachments
    flags = 0
    for bit, p in ((SPRINT, 0.4), (ADS, 0.3), (PRONE, 0.15), (DIVE, 0.05), (0x10000, 0.0), (0x8, 0.1), (0x400000, 0.05)):
        if c.chance(p):
            flags |= bit
    flags &= ~0x10000
    forward, right = 0, 0
    if c.chance(0.85):
        forward = c.pick(0, 127, -127, 64, -64, c.rng.randint(-127, 127), c.rng.randint(-127, 127))
    if c.chance(0.85):
        right = c.pick(0, 127, -128, 64, -64, c.rng.randint(-128, 127), c.rng.randint(-127, 127))
    sess = 0x10 if c.chance(0.3) else 0
    if c.chance(0.2):
        sess |= c.rng.getrandbits(32) & ~0x10
    serverTime = c.rng.randint(1000, 90000)
    state = dict(
        wd=wd, flags=flags, forward=forward, right=right, session=sess,
        weapflags=c.pick(0, 2, 0x1000000, 0x1000002, c.rng.getrandbits(32) & 0x1000003),
        weaponstate=c.pick(0, 0, 1, 2, 0x13, 0x14, 0x15, 0x16, 0x1a, 0x1d, 0x1e, 0x28),
        offhand=c.pick(0, 1, 2, 5, 12), melee=c.pick(0, 1, 2, 5, 12),
        speed=c.pick(190, 190, 0, 120, 250, 400, 63), mult=c.pick(1.0, 1.0, 0.5, 1.25, 0.0, 2.0),
        leanf=c.pick(0.0, 0.0, 0.0, 0.5, -1.0, -0.0),
        weapposfrac=c.pick(0.0, 0.0, 0.3, 1.0), waterlevel=c.pick(0, 0, 0, 1, 2, 3, 4),
        viewheight=c.pick(60, 60, 0x28, 0x16, 0x28, 11, 50),
        lerptime=c.pick(0, 0, serverTime - c.rng.randint(0, 400), serverTime + 20), lerptarget=c.pick(0x16, 0x28, 11, 60),
        lerpdown=c.pick(0, 1), servertime=serverTime,
        perks0=c.rng.getrandbits(32) if c.chance(0.3) else 0,
        perks1=c.pick(0, 0, 1 << 5, 1 << 10, (1 << 5) | (1 << 10), c.rng.getrandbits(32)),
        walking=c.pick(0, 1), sprinting=c.pick(0, 1),
        strafe=c.pick(0.8, 0.8, 1.0, 0.5, 1.3), back=c.pick(0.7, 0.7, 1.0, 0.3, 0.0),
        zmsprint=c.pick(1.37, 0.9), zmspeed=c.pick(1.21, 0.8), standing=c.pick(60, 60, 70, 11),
        msec=c.pick(1, 8, 16, 25, 50, 100, c.rng.randint(0, 120)), old=c.rng.randint(0, 255),
        bobmove=c.pick(0.0, 0.24, 0.1, 0.5, c.rng.uniform(0, 3), c.rng.uniform(0, 3)))
    return state


def setup(t, st, pm, ps, pml):
    t.uc.mem_write(ps, b'\0' * PS_SIZE)
    t.w32(pm, ps)
    t.w32(pm + 4, st['servertime'])
    t.write(pm + 0x28, struct.pack('<bb', st['forward'], st['right']))
    t.w32(ps + 0xc, st['flags'])
    t.w32(ps + 0x10, st['weapflags'])
    t.wf(ps + 0x90, st['leanf'])
    t.w32(ps + 0x94, st['speed'])
    t.w32(ps + 0x1a4, st['offhand'])
    t.w32(ps + 0x1b8, st['wd'])
    t.w32(ps + 0x1cc, st['melee'])
    t.w32(ps + 0x1d0, st['weaponstate'])
    t.wf(ps + 0x1e0, st['weapposfrac'])
    t.w32(ps + 0x204, st['viewheight'])
    t.w32(ps + 0x20c, st['lerptime'])
    t.w32(ps + 0x210, st['lerptarget'])
    t.w32(ps + 0x214, st['lerpdown'])
    t.wf(ps + 0x50c, st['mult'])
    t.w32(ps + 0x548, st['perks0'])
    t.w32(ps + 0x54c, st['perks1'])
    t.w32(ps + 0x5b8, st['waterlevel'])
    t.w32(pml + 0x28, st['msec'])
    t.w32(SESSION, st['session'])
    for addr, kind, value in ((DV_STRAFE, 2, st['strafe']), (DV_BACK, 2, st['back']), (DV_ZM_SPRINT, 2, st['zmsprint']),
                              (DV_ZM_SPEED, 2, st['zmspeed'])):
        d = t.alloc(0x60)
        t.w32(d + 0x10, kind)
        t.wf(d + 0x18, value)
        t.w32(addr, d)
    d = t.alloc(0x60)
    t.w32(d + 0x10, 6)
    t.w32(d + 0x18, st['standing'])
    t.w32(DV_STANDING, d)


def xmm0(t):
    return t.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff


# ---------------------------------------------------------------- the Python mirror of the C# port (float32 throughout) ----------

def attachments_of(wd):
    return [(wd >> 8) & 0x3f, (wd >> 14) & 0x3f, (wd >> 20) & 0x3f]


def viewmodel_weapon(st, pool):
    wd = st['wd']
    ws = st['weaponstate']
    if (st['weapflags'] & 2) and 0x15 < ws < 0x1e:
        return st['offhand']
    if ws in (0x13, 0x14, 0x15):
        if not is_use_as_melee(st['wd'], pool) and ws != 0x15:
            return st['melee']
    return wd


def is_use_as_melee(wd, pool):
    w = pool.weapons[wd & 0xff]
    r = w['bayonet'] or w['melee']
    for i in attachments_of(wd):
        if i == 0 or i not in pool.attachments:
            break
        r = r or pool.attachments[i]['melee']
    return r


def weapon_has_perk(wd, perk, pool):
    w = pool.weapons[wd & 0xff]
    bit = 1 << (perk & 0x1f)
    if (w['perks0'] if (perk >> 5) == 0 else w['perks1']) & bit:
        return True
    for i in attachments_of(wd):
        if i == 0 or i not in pool.attachments:
            return False
        a = pool.attachments[i]
        if (a['perks0'] if (perk >> 5) == 0 else a['perks1']) & bit:
            return True
    return False


def has_perk_ps(st, perk, pool):
    words = [st['perks0'], st['perks1'], 0, 0]
    if words[perk >> 5] & (1 << (perk & 0x1f)):
        return True
    return weapon_has_perk(viewmodel_weapon(st, pool), perk, pool)


def ads_move_speed_scale(wd, pool):
    w = pool.weapons[wd & 0xff]
    result = F32(w['ads']) if F32(w['ads']) > 0 else F32(1.0)
    for i in attachments_of(wd):
        if i == 0 or i not in pool.attachments:
            break
        a = F32(pool.attachments[i]['ads'])
        if not (a == F32(pool.default_ads)):   # ordered equality skips the override; unordered selects it
            result = a
    return result


def move_speed_scale(st, wd, pool):
    w = pool.weapons[wd & 0xff]
    m = F32(w['move'])
    if (st['session'] & 0x10) == 0:
        return m
    if (st['flags'] & SPRINT) and (((st['perks1'] >> 5) & 1) or weapon_has_perk(viewmodel_weapon(st, pool), 0x25, pool)):
        minimum = F32(bf(0x3f8ccccd))
        return m if (m - minimum) >= 0 else minimum
    return m


def mirror_max_speed(st, pool, stance):
    strafe, back = F32(st['strafe']), F32(st['back'])
    mx = F32(st['speed'])
    fwd, rgt = st['forward'], st['right']
    if fwd != 0:
        if rgt != 0:
            mx = mx * (((strafe - F32(1.0)) * F32(0.75) + F32(1.0) + F32(1.0)) * F32(0.5))
            if fwd < 0:
                mx = mx * ((back + F32(1.0)) * F32(0.5))
        elif fwd < 0:
            mx = mx * back
    elif rgt != 0:
        mx = mx * ((strafe - F32(1.0)) * F32(0.75) + F32(1.0))
    if st['walking']:
        mx = mx * F32(bf(0x3ecccccd))
    elif st['sprinting']:
        mx = mx * F32(1.5)
    wd = st['wd']
    if wd != 0 and (wd & 0xff) != 0:
        m = F32(pool.weapons[wd & 0xff]['move'])
        if m > 0 and (st['flags'] & ADS) == 0:
            mx = mx * move_speed_scale(st, wd, pool)
        else:
            mx = mx * ads_move_speed_scale(wd, pool)
    return F32(st['mult']) * (stance * mx)


def mirror_cmd_scale_walk(st, pool, stance):
    fwd, rgt = st['forward'], st['right']
    prone_raise = bool(st['flags'] & PRONE) and F32(st['weapposfrac']) > 0
    total = np.sqrt(F32(fwd * fwd + rgt * rgt))
    fmove = abs(F32(fwd) * F32(st['back'])) if fwd < 0 else abs(F32(fwd))
    smove = abs(F32(rgt) * F32(st['strafe']))
    mx = fmove if 0.0 <= fmove - smove else smove
    if mx == 0:
        return F32(0.0)
    scale = F32(st['speed']) * mx / (total * F32(127.0))
    leanf = F32(st['leanf'])
    if (st['flags'] & ADS) or leanf != 0 or prone_raise:
        scale = scale * F32(bf(0x3ecccccd))
    if (st['flags'] & SPRINT) and st['viewheight'] == st['standing']:
        scale = scale * F32(1.5)
    scale = stance * scale
    if st['waterlevel'] >= 1:
        scale = scale * (F32(1.0) - F32(st['waterlevel']) * F32(bf(0x3eaaaaab)) * F32(bf(0x3ecccccc)))
    if (((st['perks1'] >> 10) & 1) or weapon_has_perk(viewmodel_weapon(st, pool), 0x2a, pool)) and (st['session'] & 0x10):
        dv = F32(st['zmsprint']) if st['flags'] & SPRINT else F32(st['zmspeed'])
        scale = F32(float(dv) * float(scale))
    wd = st['wd']
    if wd != 0 and (wd & 0xff) != 0:
        m = F32(pool.weapons[wd & 0xff]['move'])
        if not (m > 0) or (st['flags'] & ADS) or prone_raise:
            scale = scale * ads_move_speed_scale(wd, pool)
        else:
            scale = scale * move_speed_scale(st, wd, pool)
    return F32(st['mult']) * scale


def mirror_calc_bob(st, pool):
    value = F32(st['msec']) * F32(st['bobmove'])
    w = pool.weapons.get(st['wd'] & 0xff)
    f = st['flags']
    if f & DIVE:
        value = value * F32(w['dtp'])
    elif (f & SPRINT) and st['viewheight'] == 0x28:
        value = value * F32(w['ducked'])
    elif ((f & SPRINT) and (st['weapflags'] & 0x1000000) == 0) or st['waterlevel'] >= 4:
        value = value * F32(w['sprint'])
    s = value + F32(st['old'])
    return int(np.trunc(s)) & 0xff if np.isfinite(s) and abs(s) < 2 ** 31 else 0   # cvttss2si overflow is 0x80000000


def _view_height_lerp(frm, to, target, down, start, now, standing):
    """T6Prone.ViewHeightLerp, client form: the standing test uses the dvar, the prone transition multiplies by 1/600f."""
    if start == 0 or to != target:
        return F32(0.0)
    if to == 40 and not (frm == 11 and not down) and (frm != standing or not down):
        return F32(0.0)
    e = F32(now - start)
    if target == 11:
        f = e * F32(bf(0x3ada740e))
    else:
        f = e / F32((200 if down else 400) if target == 40 else 200)
    return F32(min(max(float(f), 0.0), 1.0))


def mirror_stance(st):
    """T6PmoveWalk.CmdScaleForStance / T6Prone.SpeedFactor / EffectiveStance as written in C# (not read from the native result)."""
    if st['flags'] & DIVE:
        return F32(1.0)
    a = _view_height_lerp(40, 11, st['lerptarget'], st['lerpdown'], st['lerptime'], st['servertime'], st['standing'])
    b = _view_height_lerp(11, 40, st['lerptarget'], st['lerpdown'], st['lerptime'], st['servertime'], st['standing'])
    prone, crouch = F32(bf(0x3e19999a)), F32(bf(0x3f266666))
    if a != 0:
        return (F32(1.0) - a) * crouch + a * prone
    if b != 0:
        return (F32(1.0) - b) * prone + b * crouch
    vh, wl = st['viewheight'], st['waterlevel']
    if vh != 22:
        eff = 2 if vh == 40 else (1 if vh == 11 else 0)
    else:
        eff = 0 if wl > 2 else (1 if wl == 0 else 2)
    return prone if eff == 1 else crouch if eff == 2 else F32(1.0)


def native_stance(t, st, pm):
    t.call(CMD_SCALE_STANCE, [], regs={'edi': pm})
    return xmm0(t)


def build(count, seed):
    t = T6mpImage()
    sha = hashlib.sha256(open(os.environ['T6MP_EXE'], 'rb').read()).hexdigest()
    if sha != SHA256:
        raise SystemExit('t6mp.exe SHA-256 mismatch: ' + sha)
    c = Cases(seed)
    pool = WeaponPool(c)
    globals()['pool'] = pool
    pool.write(t)
    pm, ps, pml = t.alloc(0x400), t.alloc(PS_SIZE), t.alloc(0x100)
    cases = []
    mismatches = {'stance': 0, 'maxspeed': 0, 'cmdscale': 0, 'calcbob': 0}
    for _ in range(count):
        st = random_case(c, pool)
        setup(t, st, pm, ps, pml)
        stance_bits = native_stance(t, st, pm)
        setup(t, st, pm, ps, pml)
        t.call(GET_MAX_SPEED, [st['walking'], st['sprinting']], regs={'eax': pm})
        max_bits = xmm0(t)
        setup(t, st, pm, ps, pml)
        t.call(CMD_SCALE_WALK, [], regs={'ecx': pm, 'eax': pm + 4})
        walk_bits = xmm0(t)
        setup(t, st, pm, ps, pml)
        bob = t.call(CALC_BOB, [fb(F32(st['bobmove']))], regs={'eax': pm, 'edi': pml, 'esi': st['old']}) & 0xffffffff
        stance = mirror_stance(st)    # the C# transcription, compared with the native result below
        if fb(stance) != stance_bits:
            mismatches['stance'] += 1
            if mismatches['stance'] <= 5:
                print('STANCE mirror %08x native %08x' % (fb(stance), stance_bits), st)
        if True:
            mm = fb(mirror_max_speed(st, pool, stance))
            mw = fb(mirror_cmd_scale_walk(st, pool, stance))
            mb = mirror_calc_bob(st, pool)
            same = lambda a, b: a == b or (math.isnan(bf(a)) and math.isnan(bf(b)))
            if not same(mm, max_bits):
                mismatches['maxspeed'] += 1
                if mismatches['maxspeed'] <= 5:
                    print('MAXSPEED mirror %08x native %08x' % (mm, max_bits), st)
            if not same(mw, walk_bits):
                mismatches['cmdscale'] += 1
                if mismatches['cmdscale'] <= 5:
                    print('CMDSCALE mirror %08x native %08x' % (mw, walk_bits), st)
            if mb != bob:
                mismatches['calcbob'] += 1
                if mismatches['calcbob'] <= 5:
                    print('CALCBOB mirror %d native %d' % (mb, bob), st)
        row = dict(st)
        for k in ('mult', 'leanf', 'weapposfrac', 'strafe', 'back', 'zmsprint', 'zmspeed', 'bobmove'):
            row[k] = fb(F32(st[k]))
        row.update(stance=stance_bits, maxSpeed=max_bits, cmdScale=walk_bits, calcBob=bob)
        cases.append(row)
    return pool, cases, mismatches


def main():
    count = int(os.environ.get('WM_ORACLE_CASES', '6000'))
    seed = int(os.environ.get('WM_ORACLE_SEED', '20261003'))
    pool, cases, mismatches = build(count, seed)
    print('cases', len(cases), 'mirror-vs-retail mismatches', mismatches)
    if any(mismatches.values()):
        raise SystemExit('the Python mirror disagrees with the retail routines; not writing data')
    out = os.path.join(HERE, 'Data')
    os.makedirs(out, exist_ok=True)
    doc = dict(image=SHA256, seed=seed, **pool.header(), cases=cases)
    with gzip.open(os.path.join(out, 'weaponmovement.json.gz'), 'wt', encoding='utf-8') as f:
        json.dump(doc, f, separators=(',', ':'))
    print('wrote', os.path.join(out, 'weaponmovement.json.gz'))


if __name__ == '__main__':
    main()
