"""Retail differential vectors for the first-person view port (Source/BlackOps2CSharp/T6View.cs), computed by
running the isolated t6mp.exe routines in unicorn (t6mp_image.py). Writes Data/view.json.gz:

  bobcycle    BG_GetBobCycle (t6mp 0x005bdf40): bobCycle -> ST0 (double bits)
  speed       BG_GetSpeed (t6mp 0x004ec530): pm_flags, jumpTime, velocity, time -> ST0
  vbob/hbob   BG_CalculateViewMovement_Vertical/HorizontalBobFactor (t6mp 0x004237c0 / 0x005e5d40): the stance /
              water / sprint / ADS branches with distinct dvar values -> ST0
  angvec      AngleVectors (t6mp 0x0056bdc0): angles -> forward, right, up
  lean        AddLeanToPosition (t6mp 0x0062d670): position, yaw, leanf, roll 16, dist 20 -> position
  smoothz     CG_SmoothCameraZ (t6mp 0x007d5840): step state and time -> vieworg.z
  offset      CG_OffsetFirstPersonView (t6mp 0x007d5ee0) with defaultweapon_mp as weapon 0: the whole routine
  fov         CG_CalcFov's helper (t6mp 0x00797690) with a given fov: tween, tanHalfFov pair
Floats are recorded as their IEEE bit patterns.
"""
import gzip
import json
import math
import os
import random
import struct
import sys

from t6mp_image import T6mpImage

HERE = os.path.dirname(os.path.abspath(__file__))

BOBCYCLE, SPEED, VBOB, HBOB = 0x005bdf40, 0x004ec530, 0x004237c0, 0x005e5d40
ANGLEVECTORS, LEAN, SMOOTHZ, OFFSET, FOVHELPER = 0x0056bdc0, 0x0062d670, 0x007d5840, 0x007d5ee0, 0x00797690

# The bob dvars (t6mp globals, in the server's code order of the same branches).
DVARS = {
    'swimming': 0x0324f834, 'dtp': 0x0324d614, 'prone': 0x0324f83c, 'ducked': 0x0324d64c,
    'duckedAds': 0x0324d5f8, 'sprinting': 0x0324f8d0, 'standing': 0x0324d6c0, 'standingAds': 0x0324d714,
}
BOBMAX = 0x0324fa24
ZSMOOTHTIME = 0x011409d0
CGARRAY, CGSARRAY = 0x0113f18c, 0x0113f168
VARIANTS = 0x0326dd88


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def fb(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


def db(v):
    return struct.unpack('<Q', struct.pack('<d', v))[0]


class Oracle:
    def __init__(self):
        self.t = T6mpImage()
        self.rng = random.Random(0x7663)

    def setup_dvars(self, values):
        t = self.t
        for name, addr in DVARS.items():
            t.w32(addr, t.fake_dvar(5, *values[name]))
        t.w32(BOBMAX, t.fake_dvar(2, values['bobMax']))

    def random_dvars(self):
        r = self.rng
        v = {name: (f32(r.uniform(0.001, 0.1)), f32(r.uniform(0.001, 0.1))) for name in DVARS}
        v['swimming'] = (f32(r.uniform(0.5, 4)), f32(r.uniform(0.5, 4)))
        v['bobMax'] = f32(r.choice([8.0, r.uniform(0.5, 8.0)]))
        return v

    def ps(self, flags=0, wl=0, vht=60, frac=0.0):
        t = self.t
        ps = t.alloc(0x2a08)
        t.w32(ps + 0xc, flags)
        t.w32(ps + 0x5b8, wl)
        t.w32(ps + 0x204, vht)
        t.wf(ps + 0x1e0, frac)
        return ps

    def bobcycle(self):
        out = []
        for bob in list(range(0, 256)) + [256, 300, -1, 0x7fffffff]:
            self.t.reset_heap()
            ps = self.ps()
            self.t.w32(ps + 8, bob)
            self.t.call(BOBCYCLE, [ps])
            out.append({'bob': bob, 'st0': db(self.t.st0())})
        return out

    def speed(self):
        out, r = [], self.rng
        for i in range(400):
            self.t.reset_heap()
            ladder = i % 3 == 0
            ps = self.ps(flags=8 if ladder else 0)
            v = [f32(r.uniform(-400, 400)) for _ in range(3)]
            jump = r.randint(0, 2000)
            time = jump + r.choice([0, 250, 499, 500, 501, r.randint(0, 1000)])
            self.t.wf(ps + 0x34, *v)
            self.t.w32(ps + 0xc0, jump)
            self.t.call(SPEED, [ps, time])
            out.append({'flags': 8 if ladder else 0, 'v': [fb(x) for x in v], 'jump': jump, 'time': time,
                        'st0': db(self.t.st0())})
        return out

    def bob(self, function):
        out, r = [], self.rng
        cases = [(0, 0, 60), (0, 4, 60), (0x200000, 0, 60), (0, 0, 11), (0, 0, 40), (0x8000, 0, 60), (0, 0, 22),
                 (0x8000, 0, 40)]
        for i in range(1200):
            self.t.reset_heap()
            dv = self.random_dvars()
            self.setup_dvars(dv)
            flags, wl, vht = cases[i % len(cases)]
            frac = f32(r.choice([0.0, 1.0, r.random()]))
            ps = self.ps(flags, wl, vht, frac)
            cycle = f32(r.uniform(6.2831855, 12.566371))
            speed = f32(r.choice([0.0, r.uniform(0, 400), 190.0, 285.0]))
            self.t.call(function, [ps, fb(cycle), fb(speed)])
            out.append({'dvars': {k: [fb(x) for x in v] if isinstance(v, tuple) else fb(v) for k, v in dv.items()},
                        'flags': flags, 'wl': wl, 'vht': vht, 'frac': fb(frac), 'cycle': fb(cycle),
                        'speed': fb(speed), 'st0': db(self.t.st0())})
        return out

    def adsbob(self):
        """Actual client 00958c50: viewState is stack arg, output angles are EDI.

        No bob approximation/hook: executes the complete client routine and its
        weapon-selection/definition/bob callees, with authentic globals populated.
        """
        out, r = [], random.Random(0x958c50)
        cases = [(0, 0, 60), (0, 4, 60), (0x200000, 0, 60), (0, 0, 11),
                 (0, 0, 40), (0x8000, 0, 60), (0x8000, 0, 40)]
        for i in range(1400):
            t = self.t
            t.reset_heap()
            self.weapon0()
            dv = self.random_dvars()
            self.setup_dvars(dv)
            flags, wl, vht = cases[i % len(cases)]
            frac = f32(r.choice([0.0, -0.5, 0.001, 0.25, 1.0, 1.5, r.random()]))
            multiplier = f32(r.choice([0.0, -0.25, 0.1, 1.0, r.uniform(0.01, 3.0)]))
            eflags = [0, 0, 0x100, 0x200, 0x300][i % 5]
            bob = r.choice([0, 1, 63, 64, 127, 128, 254, 255, 256, -1, r.randint(0, 255)])
            speed = f32(r.choice([0.0, 190.0, 285.0, -12.0, r.uniform(0, 400)]))
            # The last two fixtures independently cover unordered SSE gates.
            if i == 1398: frac = float('nan')
            if i == 1399: frac, multiplier, eflags = 0.5, float('nan'), 0
            ps = self.ps(flags, wl, vht, frac)
            t.w32(ps + 8, bob)
            t.w32(ps + 0xfc, eflags)
            variant = t.r32(VARIANTS)
            t.wf(t.r32(variant + 8) + 1448, multiplier)
            state = t.alloc(36)
            t.w32(state, ps)
            t.wf(state + 20, speed)
            angles = t.alloc(16)
            initial = [f32(r.uniform(-20, 20)) for _ in range(3)]
            t.wf(angles, *initial)
            t.call(0x00958c50, [state], regs={'edi': angles})
            out.append({'dvars': {k: [fb(x) for x in v] if isinstance(v, tuple) else fb(v) for k, v in dv.items()},
                        'flags': flags, 'wl': wl, 'vht': vht, 'frac': fb(frac), 'mult': fb(multiplier),
                        'eflags': eflags, 'bob': bob, 'speed': fb(speed), 'angles': [fb(x) for x in initial],
                        'out': t.rbits(angles, 3)})
        return out

    def scoped(self, idle):
        """Complete scoped-camera client routines over real definition/dvar globals."""
        out, r = [], random.Random(0x9587a0 if idle else 0x958a30)
        vectors = {'Swimming': 0x0324d6f0, 'Dtp': 0x0324d758, 'Prone': 0x0324d760,
                   'Ducked': 0x0324d678, 'Sprinting': 0x0324f910, 'Standing': 0x0324fa40}
        scalars = {'Lag': 0x0324fa4c, 'AmplitudeBaseLaser': 0x0324d61c,
                   'AmplitudeRollLaser': 0x0324f888, 'AmplitudeRoll': 0x0324f988, 'Max': 0x0324d6c4}
        for i in range(900):
            t = self.t
            t.reset_heap()
            self.weapon0()
            definition = t.r32(t.r32(VARIANTS) + 8)
            overlay = 0 if i % 13 == 0 else 1
            t.w32(definition + 1428, overlay)
            ads, hip = f32(r.uniform(0, 100)), f32(r.choice([0, r.uniform(0, 100)]))
            crouch, prone = f32(r.uniform(0, 1.5)), f32(r.uniform(0, 1.5))
            aqs_sway = f32(r.uniform(0, 8))
            ads_bob = f32(r.uniform(0, 1.5))
            sprint = [f32(r.uniform(0.1, 2)) for _ in range(2)]
            dtp = [f32(r.uniform(0.1, 2)) for _ in range(2)]
            t.wf(definition + 1508, ads, hip)
            t.wf(definition + 1524, crouch, prone)
            t.wf(definition + 2112, aqs_sway)
            t.wf(definition + 1444, ads_bob)
            t.wf(definition + 660, *sprint)
            t.wf(definition + 744, *dtp)
            aim_down_sight = i % 11 != 0
            t.w32(definition + 1592, 0x100 | int(aim_down_sight))
            bob_dvars = {name: [f32(r.uniform(0.001, 0.15)) for _ in range(2)] for name in vectors}
            bob_dvars['Swimming'] = [f32(r.uniform(0.1, 4)) for _ in range(2)]
            bob_dvars.update({name: f32(r.uniform(0, 2)) for name in scalars})
            for name, address in vectors.items(): t.w32(address, t.fake_dvar(5, *bob_dvars[name]))
            for name, address in scalars.items(): t.w32(address, t.fake_dvar(2, bob_dvars[name]))
            aqs = i % 4 != 0
            style = i % 3
            t.w32(0x0324d648, t.fake_dvar(1, 0))
            t.w32(t.r32(0x0324d648) + 0x18, int(aqs))
            t.w32(0x0324fa28, t.fake_dvar(6, 0))
            t.w32(t.r32(0x0324fa28) + 0x18, style)
            flags, wl, vht = [(0, 0, 60), (0x8000, 0, 60), (0x200000, 0, 60),
                              (0, 0, 11), (0, 0, 40), (0, 4, 60)][i % 6]
            frac = f32(r.choice([0, 0.25, 1, r.random()]))
            ps = self.ps(flags, wl, vht, frac)
            eflags = [0, 4, 8][i % 3]
            bob = r.choice([0, 1, 64, 127, 128, 254, 255, -1, r.randint(0, 255)])
            speed = f32(r.choice([0, 190, 285, r.uniform(0, 400)]))
            phase = r.randint(0, 100000)
            breath, quick = f32(r.uniform(0.01, 1.5)), f32(r.uniform(0, 2))
            last = f32(r.uniform(0, 1.5))
            frame = r.randint(0, 100)
            t.w32(ps + 8, bob); t.w32(ps + 0xfc, eflags); t.w32(ps + 0x5c, phase)
            t.wf(ps + 0x4e0, breath); t.wf(ps + 0x4f4, quick)
            state, angles = t.alloc(36), t.alloc(16)
            t.w32(state, ps); t.wf(state + 20, speed, f32(f32(frame) * f32(0.001)), last)
            initial = [f32(r.uniform(-20, 20)) for _ in range(3)]
            t.wf(angles, *initial)
            if idle: t.call(0x009587a0, [state], regs={'edi': angles})
            else: t.call(0x00958a30, [state, angles])
            out.append({'overlay': overlay, 'ads': fb(ads), 'hip': fb(hip), 'crouch': fb(crouch), 'prone': fb(prone),
                        'aqsSway': fb(aqs_sway), 'adsBob': fb(ads_bob), 'sprint': [fb(x) for x in sprint],
                        'dtp': [fb(x) for x in dtp], 'aimDownSight': aim_down_sight,
                        'dvars': {k: [fb(x) for x in v] if isinstance(v, list) else fb(v) for k, v in bob_dvars.items()},
                        'aqs': aqs, 'style': style, 'flags': flags, 'wl': wl, 'vht': vht, 'frac': fb(frac),
                        'eflags': eflags, 'bob': bob, 'speed': fb(speed), 'phase': phase, 'breath': fb(breath),
                        'quick': fb(quick), 'last': fb(last), 'frame': frame, 'angles': [fb(x) for x in initial],
                        'out': t.rbits(angles, 3)})
        return out

    def angvec(self):
        out, r = [], self.rng
        for _ in range(1500):
            self.t.reset_heap()
            ang = [f32(r.uniform(-400, 400)) for _ in range(3)]
            a = self.t.alloc(64)
            self.t.wf(a, *ang)
            self.t.call(ANGLEVECTORS, [a, a + 16, a + 32, a + 48])
            out.append({'a': [fb(x) for x in ang], 'f': self.t.rbits(a + 16, 3), 'r': self.t.rbits(a + 32, 3),
                        'u': self.t.rbits(a + 48, 3)})
        return out

    def lean(self):
        out, r = [], self.rng
        for i in range(600):
            self.t.reset_heap()
            pos = [f32(r.uniform(-4000, 4000)) for _ in range(3)]
            yaw = f32(r.uniform(-360, 360))
            leanf = f32(0.0 if i % 10 == 0 else r.uniform(-1, 1))
            p = self.t.alloc(16)
            self.t.wf(p, *pos)
            self.t.call(LEAN, [p, fb(yaw), fb(leanf), fb(16.0), fb(20.0)])
            out.append({'p': [fb(x) for x in pos], 'yaw': fb(yaw), 'lean': fb(leanf), 'out': self.t.rbits(p, 3)})
        return out

    def cg(self):
        cg = self.t.alloc(0x90000)
        self.t.w32(CGARRAY, cg)
        return cg

    def smoothz(self):
        out, r = [], self.rng
        for i in range(600):
            self.t.reset_heap()
            cg = self.cg()
            smooth = f32(r.choice([0.1, 0.1, 0.05, r.uniform(0.0, 0.3)]))
            self.t.w32(ZSMOOTHTIME, self.t.fake_dvar(2, smooth))
            change = f32(0.0 if i % 11 == 0 else r.uniform(-16, 16))
            start = r.randint(0, 10000)
            time = start + r.randint(-20, 150)
            z = f32(r.uniform(-500, 500))
            self.t.wf(cg + 0x80b58, change)
            self.t.w32(cg + 0x80b54, start)
            self.t.w32(cg + 0x4808c, time)
            self.t.wf(cg + 0x4d8cc, z)
            self.t.call(SMOOTHZ, regs={'edi': cg})
            out.append({'smooth': fb(smooth), 'change': fb(change), 'start': start, 'time': time, 'z': fb(z),
                        'out': self.t.rbits(cg + 0x4d8cc)[0]})
        return out

    def weapon0(self):
        """bg_weaponVariantDefs[0] = defaultweapon_mp's view fields (the values T6ViewWeaponDef records)."""
        t = self.t
        variant = t.alloc(716)
        weapdef = t.alloc(2448)
        attachments = t.alloc(64 * 4)
        t.w32(VARIANTS, variant)
        t.w32(variant + 8, weapdef)
        t.w32(variant + 0x1c, attachments)
        t.wf(weapdef + 632, 0.0)
        t.wf(weapdef + 668, 1.0)
        t.wf(weapdef + 752, 1.0)
        t.w32(weapdef + 1428, 0)
        t.wf(weapdef + 1444, 0.1)
        t.wf(weapdef + 1448, 0.1)
        t.wf(weapdef + 1524, 0.75)
        t.wf(weapdef + 1528, 0.25)
        t.w32(weapdef + 1592, 0x101)

    def offset(self):
        out, r = [], self.rng
        cases = [(0, 0, 60), (0x8000, 0, 60), (0, 0, 40), (0, 0, 11), (0, 4, 60), (0x200000, 0, 60)]
        for i in range(1500):
            t = self.t
            t.reset_heap()
            self.weapon0()
            dv = self.random_dvars()
            self.setup_dvars(dv)
            cg = self.cg()
            snap = t.alloc(0x2a20)
            t.w32(cg + 0x28, snap)
            nextpm = 6 if i % 97 == 0 else 0
            t.w32(snap + 0x10 + 4, nextpm)
            ps = cg + 0x480a8
            flags, wl, vht = cases[i % len(cases)]
            t.w32(ps + 0xc, flags)
            t.w32(ps + 0x5b8, wl)
            t.w32(ps + 0x204, vht)
            eflags = 0x100 if i % 89 == 0 else 0
            t.w32(ps + 0xfc, eflags)
            vehicle = 7 if i % 53 == 0 else 0x3ff
            t.w32(ps + 0x14c, vehicle)
            origin = [f32(r.uniform(-3000, 3000)) for _ in range(3)]
            t.wf(ps + 0x28, *origin)
            vhc = f32(r.choice([60.0, 40.0, 11.0, r.uniform(11, 60)]))
            t.wf(ps + 0x208, vhc)
            leanf = f32(r.choice([0.0, 0.0, r.uniform(-1, 1)]))
            t.wf(ps + 0x90, leanf)
            time = r.randint(1000, 100000)
            t.w32(cg + 0x4808c, time)
            t.w32(cg + 0x48088, r.randint(1, 50))
            damage = r.choice([0, 0, time - r.randint(0, 600)])
            t.w32(cg + 0x69770, damage)
            vdp, vdr = f32(r.uniform(-20, 20)), f32(r.uniform(-20, 20))
            t.wf(cg + 0x697a8, vdp, vdr)
            fbob = f32(r.uniform(6.2831855, 12.566371))
            xy = f32(r.choice([0.0, r.uniform(0, 400)]))
            t.wf(cg + 0x697b4, fbob, xy)
            ang = [f32(r.uniform(-89, 89)), f32(r.uniform(-180, 360)), f32(r.choice([0.0, r.uniform(-10, 10)]))]
            t.wf(cg + 0x648f0, *ang)
            org = [origin[0], origin[1], origin[2]]
            if i % 7 == 0:
                org = [f32(x + r.uniform(-3, 3)) for x in origin]
            t.wf(cg + 0x4d8c4, *org)
            landtime = time - r.choice([r.randint(-50, 500), 0, 149, 150, 151, 449, 450])
            landchange = f32(-r.randint(0, 24))
            t.w32(cg + 0x4d884, landtime)
            t.wf(cg + 0x4d880, landchange)
            t.call(OFFSET, regs={'esi': cg})
            out.append({
                'dvars': {k: [fb(x) for x in v] if isinstance(v, tuple) else fb(v) for k, v in dv.items()},
                'nextpm': nextpm, 'flags': flags, 'wl': wl, 'vht': vht, 'eflags': eflags, 'vehicle': vehicle,
                'origin': [fb(x) for x in origin], 'vhc': fb(vhc), 'leanf': fb(leanf), 'time': time,
                'damage': damage, 'vdmg': [fb(vdp), fb(vdr)], 'fbob': fb(fbob), 'xy': fb(xy),
                'ang': [fb(x) for x in ang], 'org': [fb(x) for x in org], 'landtime': landtime,
                'landchange': fb(landchange),
                'out_org': t.rbits(cg + 0x4d8c4, 3), 'out_ang': t.rbits(cg + 0x648f0, 3)})
        return out

    def fov(self):
        out, r = [], self.rng
        for i in range(800):
            t = self.t
            t.reset_heap()
            cg = self.cg()
            cgs = t.alloc(0x1000)
            t.w32(CGSARRAY, cgs)
            aspect = f32(r.choice([16 / 9, 4 / 3, 1.0, 0.75, 0.5, 21 / 9, 0.0, r.uniform(0.2, 3)]))
            t.wf(cgs + 0x10, aspect)
            time = r.randint(0, 100000)
            t.w32(cg + 0x4808c, time)
            tween_start = r.choice([0, time - r.randint(0, 500), time + 10])
            duration = f32(r.choice([0.0, 0.0, r.uniform(0.05, 0.5)]))
            start_fov = f32(r.uniform(20, 90))
            t.w32(cg + 0x64948, tween_start)
            t.wf(cg + 0x6494c, duration)
            t.wf(cg + 0x64944, start_fov)
            fov = f32(r.choice([65.0, 80.0, r.uniform(10, 160)]))
            slots = t.alloc(32)
            t.wf(slots, fov)
            t.call(FOVHELPER, [slots + 4, slots + 8, slots + 12], regs={'esi': slots, 'ecx': 0, 'eax': 0})
            out.append({'aspect': fb(aspect), 'time': time, 'tweenStart': tween_start, 'duration': fb(duration),
                        'startFov': fb(start_fov), 'fov': fb(fov), 'out_fov': t.rbits(slots)[0],
                        'raw': t.rbits(slots + 4)[0], 'tanx': t.rbits(slots + 8)[0], 'tany': t.rbits(slots + 12)[0],
                        'tweenStartOut': t.r32(cg + 0x64948), 'lastFov': t.rbits(cg + 0x64914)[0]})
        return out


def main():
    o = Oracle()
    if '--adsbob-only' in sys.argv or '--scoped-only' in sys.argv:
        path = os.path.join(HERE, 'Data', 'view.json.gz')
        with gzip.open(path, 'rt') as f:
            data = json.load(f)
        if '--adsbob-only' in sys.argv: data['adsbob'] = o.adsbob()
        else: data['scopedIdle'], data['scopedBob'] = o.scoped(True), o.scoped(False)
        with gzip.open(path, 'wt') as f:
            json.dump(data, f)
        print({k: len(v) for k, v in data.items() if k in ('adsbob', 'scopedIdle', 'scopedBob')})
        return
    data = {'bobcycle': o.bobcycle(), 'speed': o.speed(), 'vbob': o.bob(VBOB), 'hbob': o.bob(HBOB),
            'angvec': o.angvec(), 'lean': o.lean(), 'smoothz': o.smoothz(), 'offset': o.offset(), 'fov': o.fov(),
            'adsbob': o.adsbob(), 'scopedIdle': o.scoped(True), 'scopedBob': o.scoped(False)}
    os.makedirs(os.path.join(HERE, 'Data'), exist_ok=True)
    with gzip.open(os.path.join(HERE, 'Data', 'view.json.gz'), 'wt') as f:
        json.dump(data, f)
    print({k: len(v) for k, v in data.items()})


if __name__ == '__main__':
    main()
