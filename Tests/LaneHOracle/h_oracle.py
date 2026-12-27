"""Retail differential vectors for lane H (stance / view angles), computed by running the isolated routines of the retail
dedicated server (CoDMPServer_s_PC.exe) in unicorn (../GjkOracle/retail_image.py: only functions are emulated, never the
game). Writes Data/laneh.json.gz, which Tests/LaneHOracleTests.cs replays against Source/BlackOps2CSharp/T6Angles.cs and
T6ViewAngles.cs, every float compared bit for bit (the x87 results are compared as the doubles the stack holds).

  norm360    AngleNormalize360   0x006f74c0  xmm0 -> xmm0
  angsub     AngleSubtract       0x006f7510  xmm0, [esp+4] -> ST0
  vecpitch   vectopitch          0x006f5e00  esi = vec3 -> xmm0   (calls the CRT _sqrtf / _atan2f in the image)
  vecangles  vectoangles         0x006f5eb0  esi = vec3, edi = out vec3
  vecyaw     vectoyaw            0x006f5d40  ecx = vec2 -> xmm0
  pyaw       PitchForYawOnNormal 0x006f7f10  xmm0 = yaw, edx = normal -> xmm0  (___libm_sse2_atanf)
  lean       AddLeanToPosition   0x00708050  esi = position, [esp+4] yaw, [esp+8] lean, 16, 20
  calcpitch  PM_CalcPlayerPitch  0x0084cf60  eax = playerState, ecx = pml -> ST0
  clamp      PM_UpdateViewAngles_Clamp          0x0084e160  edi = playerState, [esp+4] cmd (the two dvars faked)
  range      PM_UpdateViewAngles_RangeLimited   0x0084e2f0  [esp+4] playerState
  pitchclamp PM_UpdateViewAngles_PronePitchClamp 0x0084e880 esi = playerState
  yawclamp   PM_UpdateViewAngles_ProneYawClamp   0x0084e640 esi = playerState, delta, 0, old, new (bg_prone_yawcap faked)
"""
import gzip
import json
import os
import random
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, '..', 'GjkOracle'))
from retail_image import RetailImage  # noqa: E402
from unicorn.x86_const import UC_X86_REG_FP0, UC_X86_REG_FPSW  # noqa: E402

NORM360, ANGSUB, VECPITCH, VECANGLES, PYAW, LEAN = 0x006f74c0, 0x006f7510, 0x006f5e00, 0x006f5eb0, 0x006f7f10, 0x00708050
VECYAW = 0x006f5d40
CALCPITCH, CLAMP, RANGE, PITCHCLAMP, YAWCLAMP = 0x0084cf60, 0x0084e160, 0x0084e2f0, 0x0084e880, 0x0084e640
# dvar_t pointers (globals) the routines read.
DV_LADDER, LADDERCLAMP = 0x023ea510, 0x0084e480
DV_PITCH_UP, DV_PITCH_DOWN, DV_YAWCAP = 0x023e8188, 0x023e8134, 0x023ea3a4
# playerState_s offsets (ghidra_types.h): delta_angles, viewangles, proneDirection / proneTorsoPitch, clamp base / range.
PS_DELTA, PS_VIEW, PS_PRONE_DIR, PS_PRONE_TORSO, PS_CLAMP_BASE, PS_CLAMP_RANGE = 0x98, 0x1f8, 0x464, 0x46c, 0x218, 0x220
PS_SIZE = 0x2a08


def fb(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def db(v):
    return struct.unpack('<Q', struct.pack('<d', v))[0]


def bf(b):
    return struct.unpack('<f', struct.pack('<I', b))[0]


class Oracle:
    def __init__(self):
        self.img = RetailImage()
        self.rng = random.Random(0x4c48)

    def st0(self):
        img = self.img
        top = (img.uc.reg_read(UC_X86_REG_FPSW) >> 11) & 7
        mantissa, exponent = img.uc.reg_read(UC_X86_REG_FP0 + top)
        sign = -1.0 if exponent & 0x8000 else 1.0
        e = exponent & 0x7fff
        if e == 0 and mantissa == 0:
            return sign * 0.0
        return sign * mantissa * 2.0 ** (e - 16383 - 63)

    def xmm0_bits(self):
        return self.img.xmm(0) & 0xffffffff

    def dvar(self, global_address, value):
        img = self.img
        d = img.alloc(0x40)
        img.w32(d + 0x10, 2)  # DVAR_TYPE_FLOAT
        img.wf(d + 0x18, value)
        img.w32(global_address, d)

    # ---- value generators ------------------------------------------------------------------------------------
    def angle(self):
        r = self.rng.random()
        if r < 0.12:
            return self.rng.choice([0.0, -0.0, 90.0, -90.0, 180.0, -180.0, 360.0, -360.0, 270.0, 359.99997, 0.5, 45.0,
                                    1e-7, -1e-7, 720.0, 179.99998, -179.99998, 35.0, 145.0, 85.0, -85.0])
        if r < 0.6:
            return f32(self.rng.uniform(-400, 400))
        if r < 0.85:
            return f32(self.rng.uniform(-3000, 3000))
        return f32(self.rng.uniform(-1, 1) * 10 ** self.rng.randint(-6, 4))

    def vec(self):
        r = self.rng.random()
        if r < 0.08:
            return [0.0, 0.0, self.rng.choice([0.0, 1.0, -1.0, 5.0, -5.0, 1e-30, -0.0])]
        if r < 0.12:
            return [self.rng.choice([0.0, -0.0]), self.rng.uniform(-1, 1), self.rng.uniform(-1, 1)]
        if r < 0.5:
            v = [self.rng.gauss(0, 1) for _ in range(3)]
            n = sum(c * c for c in v) ** 0.5 or 1.0
            return [f32(c / n) for c in v]
        if r < 0.8:
            return [f32(self.rng.uniform(-300, 300)) for _ in range(3)]
        return [f32(self.rng.uniform(-1, 1) * 10 ** self.rng.randint(-8, 6)) for _ in range(3)]

    # ---- the routines ----------------------------------------------------------------------------------------
    def run(self, count):
        out = {}
        img = self.img

        out['norm360'] = []
        for _ in range(count):
            a = self.angle()
            img.call(NORM360, xmm={0: fb(a)})
            out['norm360'].append([fb(a), self.xmm0_bits()])

        out['angsub'] = []
        for _ in range(count):
            a1, a2 = self.angle(), self.angle()
            img.call(ANGSUB, args=[fb(a2)], xmm={0: fb(a1)})
            out['angsub'].append([fb(a1), fb(a2), db(self.st0())])

        scratch = img.alloc(64)
        out['vecpitch'] = []
        for _ in range(count):
            v = self.vec()
            img.wf(scratch, *v)
            img.call(VECPITCH, regs={'esi': scratch})
            out['vecpitch'].append([[fb(c) for c in v], self.xmm0_bits()])

        out['vecangles'] = []
        dst = img.alloc(16)
        for _ in range(count):
            v = self.vec()
            img.wf(scratch, *v)
            img.wf(dst, 7.0, 7.0, 7.0)
            img.call(VECANGLES, regs={'esi': scratch, 'edi': dst})
            out['vecangles'].append([[fb(c) for c in v], img.rfbits(dst, 3)])

        out['vecyaw'] = []
        for _ in range(count):
            v = self.vec()[:2]
            img.wf(scratch, *v)
            img.call(VECYAW, ecx=scratch)
            out['vecyaw'].append([[fb(c) for c in v], self.xmm0_bits()])

        out['pyaw'] = []
        for _ in range(count):
            yaw = self.angle()
            n = self.vec()
            img.wf(scratch, *n)
            img.call(PYAW, xmm={0: fb(yaw)}, regs={'edx': scratch})
            out['pyaw'].append([fb(yaw), [fb(c) for c in n], self.xmm0_bits()])

        out['lean'] = []
        for _ in range(count):
            pos = [f32(self.rng.uniform(-3000, 3000)) for _ in range(3)]
            yaw = self.angle()
            lean = self.rng.choice([0.0, 1.0, -1.0, 0.5, -0.5, f32(self.rng.uniform(-1, 1)), f32(self.rng.uniform(-1, 1)),
                                    0.999, -0.001])
            img.wf(scratch, *pos)
            img.call(LEAN, args=[fb(yaw), fb(lean), fb(16.0), fb(20.0)], regs={'esi': scratch})
            out['lean'].append([[fb(c) for c in pos], fb(yaw), fb(lean), img.rfbits(scratch, 3)])

        out['calcpitch'] = []
        ps = img.alloc(PS_SIZE)
        pml = img.alloc(0x100)
        for _ in range(count):
            yaw = self.angle()
            walking = self.rng.choice([0, 1, 1, 1])
            n = self.vec()
            img.wf(ps + 0x1fc, yaw)
            img.w32(pml + 0x30, walking)
            img.wf(pml + 0x40, *n)
            img.call(CALCPITCH, ecx=pml, regs={'eax': ps})
            out['calcpitch'].append([fb(yaw), walking, [fb(c) for c in n], db(self.st0())])

        out['clamp'] = []
        cmd = img.alloc(0x100)
        for _ in range(count):
            up = self.rng.choice([85.0, 85.0, 60.0, 30.0, 90.0, 0.0])
            down = self.rng.choice([85.0, 85.0, 60.0, 30.0, 90.0, 0.0])
            self.dvar(DV_PITCH_UP, up)
            self.dvar(DV_PITCH_DOWN, down)
            angles = [self.rng.randint(0, 65535), self.rng.randint(0, 65535)]
            delta = [self.angle(), self.angle()]
            img.write(ps, b'\0' * 0x600)
            img.wfbits(ps + PS_DELTA, fb(delta[0]), fb(delta[1]))
            img.write(cmd + 0xc, struct.pack('<ii', *angles))
            img.call(CLAMP, args=[cmd, 0], regs={'edi': ps})
            out['clamp'].append([fb(up), fb(down), angles, [fb(c) for c in delta],
                                 img.rfbits(ps + PS_DELTA, 2), img.rfbits(ps + PS_VIEW, 2)])

        out['range'] = []
        for _ in range(count):
            clamp_base = [self.angle(), self.angle()]
            clamp_range = [self.rng.choice([0.0, 180.0, 360.0, 20.0, 45.0, f32(self.rng.uniform(0, 200)), 359.0]),
                           self.rng.choice([0.0, 180.0, 360.0, 30.0, 90.0, f32(self.rng.uniform(0, 200)), 359.0])]
            view = [self.angle(), self.angle()]
            delta = [self.angle(), self.angle()]
            img.write(ps, b'\0' * 0x600)
            img.wfbits(ps + PS_DELTA, fb(delta[0]), fb(delta[1]))
            img.wfbits(ps + PS_VIEW, fb(view[0]), fb(view[1]))
            img.wfbits(ps + PS_CLAMP_BASE, fb(clamp_base[0]), fb(clamp_base[1]))
            img.wfbits(ps + PS_CLAMP_RANGE, fb(clamp_range[0]), fb(clamp_range[1]))
            img.call(RANGE, args=[ps, 0])
            out['range'].append([[fb(c) for c in clamp_base], [fb(c) for c in clamp_range], [fb(c) for c in view],
                                 [fb(c) for c in delta], img.rfbits(ps + PS_DELTA, 2), img.rfbits(ps + PS_VIEW, 2)])

        out['pitchclamp'] = []
        for _ in range(count):
            torso, view, delta = self.angle(), self.angle(), self.angle()
            img.write(ps, b'\0' * 0x600)
            img.wf(ps + PS_PRONE_TORSO, torso)
            img.wf(ps + PS_VIEW, view)
            img.wf(ps + PS_DELTA, delta)
            img.call(PITCHCLAMP, regs={'esi': ps})
            out['pitchclamp'].append([fb(torso), fb(view), fb(delta), img.rfbits(ps + PS_DELTA, 1)[0],
                                      img.rfbits(ps + PS_VIEW, 1)[0]])

        out['yawclamp'] = []
        for _ in range(count):
            cap = self.rng.choice([45.0, 45.0, 30.0, 90.0, 0.0, 10.0])
            self.dvar(DV_YAWCAP, cap)
            delta, old, new = self.angle(), self.angle(), self.angle()
            direction, view, ddelta = self.angle(), self.angle(), self.angle()
            img.write(ps, b'\0' * 0x600)
            img.wf(ps + PS_PRONE_DIR, direction)
            img.wf(ps + PS_VIEW + 4, view)
            img.wf(ps + PS_DELTA + 4, ddelta)
            img.call(YAWCLAMP, args=[fb(delta), 0, fb(old), fb(new)], regs={'esi': ps})
            out['yawclamp'].append([fb(cap), fb(delta), fb(old), fb(new), fb(direction), fb(view), fb(ddelta),
                                    img.rfbits(ps + PS_DELTA + 4, 1)[0], img.rfbits(ps + PS_VIEW + 4, 1)[0]])
        out['ladderclamp'] = []
        for _ in range(count):
            cap = self.rng.choice([25.0, 30.0, 45.0, 60.0, 0.0])
            self.dvar(DV_LADDER, cap)
            lv = [f32(self.rng.uniform(-1, 1)), f32(self.rng.uniform(-1, 1))] if self.rng.random() > 0.05 else [0.0, 0.0]
            view, ddelta = self.angle(), self.angle()
            img.write(ps, b'\0' * 0x600)
            img.wfbits(ps + 0xb4, fb(lv[0]), fb(lv[1]))
            img.wf(ps + PS_VIEW + 4, view)
            img.wf(ps + PS_DELTA + 4, ddelta)
            img.call(LADDERCLAMP, regs={'esi': ps})
            out['ladderclamp'].append([fb(cap), [fb(c) for c in lv], fb(view), fb(ddelta),
                                       img.rfbits(ps + PS_DELTA + 4, 1)[0], img.rfbits(ps + PS_VIEW + 4, 1)[0]])
        import composites as C
        out['friction'] = []
        for _ in range(count):
            c = C.friction_case(self.rng)
            bits = C.friction_server(self.img, c)
            out['friction'].append(C.friction_row(c) + [list(bits)])
        out['setdir'] = []
        for _ in range(count):
            c = C.setdir_case(self.rng)
            out['setdir'].append(C.setdir_row(c) + [C.setdir_server(self.img, c)[0]])
        out['doslide'] = []
        for _ in range(count):
            c = C.doslide_case(self.rng)
            out['doslide'].append(C.doslide_row(c) + [list(C.doslide_server(self.img, c))])
        out['capview'] = []
        for _ in range(count):
            c = C.capview_case(self.rng)
            out['capview'].append(C.capview_row(c) + [list(C.capview_server(self.img, c))])
        out['flymove'] = []
        for _ in range(count):
            c = C.flymove_case(self.rng)
            out['flymove'].append(C.flymove_row(c) + [list(C.flymove_server(self.img, c))])
        out['dmgscale'] = []
        for _ in range(count):
            c = C.dmgscale_case(self.rng)
            out['dmgscale'].append(C.dmgscale_row(c) + [db(struct.unpack('<f', struct.pack('<I', C.dmgscale_server(self.img, c)))[0])])
        out['pronepitch'] = []
        for _ in range(count):
            c = C.pronepitch_case(self.rng)
            out['pronepitch'].append(C.pronepitch_row(c) + [list(C.pronepitch_server(self.img, c))])
        out['calcbob'] = []
        for _ in range(count):
            c = C.calcbob_case(self.rng)
            out['calcbob'].append(C.calcbob_row(c) + [C.calcbob_server(self.img, c)])
        out['smooth'] = []
        for _ in range(count):
            c = C.smooth_case(self.rng)
            out['smooth'].append(C.smooth_row(c) + [list(C.smooth_server(self.img, c))])
        out['airclip'] = []
        for _ in range(count):
            c = C.airclip_case(self.rng)
            out['airclip'].append(C.airclip_row(c) + [list(C.airclip_server(self.img, c))])
        out['crashdmg'] = []
        for _ in range(count):
            c = C.crashdmg_case(self.rng)
            out['crashdmg'].append(C.crashdmg_row(c) + [C.crashdmg_server(self.img, c)])
        out['dtpair'] = []
        for _ in range(count):
            c = C.dtpair_case(self.rng)
            out['dtpair'].append(C.dtpair_row(c) + [list(C.dtpair_server(self.img, c))])
        out['dtpfric'] = []
        for _ in range(count):
            c = C.dtpfric_case(self.rng)
            out['dtpfric'].append(C.dtpfric_row(c) + [list(C.dtpfric_server(self.img, c))])
        out['dtpstart'] = []
        for _ in range(count):
            c = C.dtpstart_case(self.rng)
            out['dtpstart'].append(C.dtpstart_row(c) + [list(C.dtpstart_server(self.img, c))])
        out['sprintscale'] = []
        for _ in range(count):
            c = C.sprintscale_case(self.rng)
            out['sprintscale'].append(C.sprintscale_row(c) + [C.sprintscale_server(self.img, c)])
        out['walk'] = []
        for _ in range(count):
            c = C.walk_case(self.rng)
            out['walk'].append(C.walk_row(c) + [list(C.walk_server(self.img, c))])
        out['air'] = []
        for _ in range(count):
            c = C.air_case(self.rng, swim=False)
            out['air'].append(C.air_row(c) + [list(C.air_server(self.img, c))])
        out['swim'] = []
        for _ in range(count):
            c = C.air_case(self.rng, swim=True)
            out['swim'].append(C.air_row(c) + [list(C.swim_server(self.img, c))])
        out['dtpupdate'] = []
        for _ in range(count):
            c = C.dtpupdate_case(self.rng)
            out['dtpupdate'].append(C.dtpupdate_row(c) + [list(C.dtpupdate_server(self.img, c))])
        out['dtpend'] = []
        for _ in range(count):
            c = C.dtpupdate_case(self.rng)
            out['dtpend'].append(C.dtpupdate_row(c) + [list(C.dtpend_server(self.img, c))])
        return out

if __name__ == '__main__':
    count = int(sys.argv[1]) if len(sys.argv) > 1 else 4000
    data = Oracle().run(count)
    path = os.path.join(HERE, 'Data', 'laneh.json.gz')
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with gzip.open(path, 'wt') as f:
        json.dump(data, f, separators=(',', ':'))
    print({k: len(v) for k, v in data.items()}, '->', path)
