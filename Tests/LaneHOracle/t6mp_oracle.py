"""The t6mp twin of h_oracle.py: the same routines and the same sections, computed by the isolated routines of the retail CLIENT
image (E:\\GudStuff\\t6mp.exe, the authority for gameplay arithmetic) in unicorn. Writes Data/lanehc.json.gz, replayed by
Tests/LaneHOracleTests.cs against the T6ArithmeticImage.Client forms. Counterparts (confirmed by disassembly):
  AngleNormalize360 0x0062c920 (ST0)   AngleSubtract 0x006801b0 (ST0)   vectoyaw 0x005d9310 (ST0)   vectoangles 0x005cd2a0
  PitchForYawOnNormal 0x004cdb10 (ST0) AddLeanToPosition 0x0062d670       PM_CalcPlayerPitch 0x00942900 (eax ps, esi pml -> xmm0)
  Clamp 0x00942d10 (esi ps, edi cmd)   RangeLimited 0x0044c000 (cdecl ps)  PronePitchClamp 0x009430d0 (esi ps)
  ProneYawClamp 0x00942f60 (esi ps, stack delta / blocked / old / new)
vectopitch is inlined in t6mp's vectoangles: its section holds the pitch component of the same calls.
"""
import gzip
import json
import os
import struct
import sys

os.environ.setdefault('T6MP_EXE', r'E:\GudStuff\t6mp.exe')
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, '..', 'ViewOracle'))
from h_oracle import Oracle, fb, f32, db, PS_DELTA, PS_VIEW, PS_PRONE_DIR, PS_PRONE_TORSO, PS_CLAMP_BASE, PS_CLAMP_RANGE, PS_SIZE  # noqa: E402
from t6mp_image import T6mpImage  # noqa: E402
from unicorn.x86_const import UC_X86_REG_XMM0  # noqa: E402

NORM360, ANGSUB, VECYAW, VECANGLES, PYAW, LEAN = 0x0062c920, 0x006801b0, 0x005d9310, 0x005cd2a0, 0x004cdb10, 0x0062d670
CALCPITCH, CLAMP, RANGE, PITCHCLAMP, YAWCLAMP = 0x00942900, 0x00942d10, 0x0044c000, 0x009430d0, 0x00942f60
LADDERCLAMP, DV_LADDER = 0x00942e90, 0x0324f9e8
DV_UP, DV_DOWN, DV_YAWCAP = 0x0324d660, 0x0324d60c, 0x0324f878


class Twin(Oracle):
    """Generators of h_oracle.Oracle (same seed, same values), t6mp calls."""

    def __init__(self):
        super().__init__()
        self.t = T6mpImage()

    def xmm0_bits(self):
        return self.t.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff

    def run(self, count):
        t = self.t
        out = {}
        out['norm360'] = []
        for _ in range(count):
            a = self.angle()
            t.call(NORM360, [fb(a)])
            out['norm360'].append([fb(a), fb(f32(t.st0()))])
        out['angsub'] = []
        for _ in range(count):
            a1, a2 = self.angle(), self.angle()
            t.call(ANGSUB, [fb(a1), fb(a2)])
            out['angsub'].append([fb(a1), fb(a2), db(t.st0())])
        scratch = t.alloc(64)
        out['vecpitch'] = []   # the pitch component of vectoangles (vectopitch is inlined)
        out['vecangles'] = []
        dst = t.alloc(16)
        for _ in range(count):
            v = self.vec()
            t.wf(scratch, *v)
            t.wf(dst, 7.0, 7.0, 7.0)
            t.call(VECANGLES, [scratch, dst])
            bits = t.rbits(dst, 3)
            out['vecpitch'].append([[fb(c) for c in v], bits[0]])
            out['vecangles'].append([[fb(c) for c in v], bits])
        out['vecyaw'] = []
        for _ in range(count):
            v = self.vec()[:2]
            t.wf(scratch, *v)
            t.call(VECYAW, [scratch])
            out['vecyaw'].append([[fb(c) for c in v], fb(f32(t.st0()))])
        out['pyaw'] = []
        for _ in range(count):
            yaw = self.angle()
            n = self.vec()
            t.wf(scratch, *n)
            t.call(PYAW, [fb(yaw), scratch])
            out['pyaw'].append([fb(yaw), [fb(c) for c in n], fb(f32(t.st0()))])
        out['lean'] = []
        for _ in range(count):
            pos = [f32(self.rng.uniform(-3000, 3000)) for _ in range(3)]
            yaw = self.angle()
            lean = self.rng.choice([0.0, 1.0, -1.0, 0.5, -0.5, f32(self.rng.uniform(-1, 1)), f32(self.rng.uniform(-1, 1)),
                                    0.999, -0.001])
            t.wf(scratch, *pos)
            t.call(LEAN, [scratch, fb(yaw), fb(lean), fb(16.0), fb(20.0)])
            out['lean'].append([[fb(c) for c in pos], fb(yaw), fb(lean), t.rbits(scratch, 3)])
        out['calcpitch'] = []
        ps, pml = t.alloc(PS_SIZE), t.alloc(0x100)
        for _ in range(count):
            yaw = self.angle()
            walking = self.rng.choice([0, 1, 1, 1])
            n = self.vec()
            t.wf(ps + 0x1fc, yaw)
            t.w32(pml + 0x30, walking)
            t.wf(pml + 0x40, *n)
            t.call(CALCPITCH, [], regs={'eax': ps, 'esi': pml})
            out['calcpitch'].append([fb(yaw), walking, [fb(c) for c in n], db(f32(struct.unpack('<f', struct.pack('<I', self.xmm0_bits()))[0]))])
        out['clamp'] = []
        cmd = t.alloc(0x100)
        for _ in range(count):
            up = self.rng.choice([85.0, 85.0, 60.0, 30.0, 90.0, 0.0])
            down = self.rng.choice([85.0, 85.0, 60.0, 30.0, 90.0, 0.0])
            # the t6mp globals: DV_UP is read first, into [esp+8]; the server's up/down roles are kept by the swap check below
            t.w32(DV_UP, t.fake_dvar(2, up))
            t.w32(DV_DOWN, t.fake_dvar(2, down))
            angles = [self.rng.randint(0, 65535), self.rng.randint(0, 65535)]
            delta = [self.angle(), self.angle()]
            t.write(ps, b'\0' * 0x600)
            t.write(ps + PS_DELTA, struct.pack('<2f', *delta))
            t.write(cmd + 0xc, struct.pack('<ii', *angles))
            t.call(CLAMP, [], regs={'esi': ps, 'edi': cmd})
            out['clamp'].append([fb(up), fb(down), angles, [fb(c) for c in delta], t.rbits(ps + PS_DELTA, 2), t.rbits(ps + PS_VIEW, 2)])
        out['range'] = []
        for _ in range(count):
            clamp_base = [self.angle(), self.angle()]
            clamp_range = [self.rng.choice([0.0, 180.0, 360.0, 20.0, 45.0, f32(self.rng.uniform(0, 200)), 359.0]),
                           self.rng.choice([0.0, 180.0, 360.0, 30.0, 90.0, f32(self.rng.uniform(0, 200)), 359.0])]
            view = [self.angle(), self.angle()]
            delta = [self.angle(), self.angle()]
            t.write(ps, b'\0' * 0x600)
            t.write(ps + PS_DELTA, struct.pack('<2f', *delta))
            t.write(ps + PS_VIEW, struct.pack('<2f', *view))
            t.write(ps + PS_CLAMP_BASE, struct.pack('<2f', *clamp_base))
            t.write(ps + PS_CLAMP_RANGE, struct.pack('<2f', *clamp_range))
            t.call(RANGE, [ps, 0])
            out['range'].append([[fb(c) for c in clamp_base], [fb(c) for c in clamp_range], [fb(c) for c in view],
                                 [fb(c) for c in delta], t.rbits(ps + PS_DELTA, 2), t.rbits(ps + PS_VIEW, 2)])
        out['pitchclamp'] = []
        for _ in range(count):
            torso, view, delta = self.angle(), self.angle(), self.angle()
            t.write(ps, b'\0' * 0x600)
            t.wf(ps + PS_PRONE_TORSO, torso)
            t.wf(ps + PS_VIEW, view)
            t.wf(ps + PS_DELTA, delta)
            t.call(PITCHCLAMP, [], regs={'esi': ps})
            out['pitchclamp'].append([fb(torso), fb(view), fb(delta), t.rbits(ps + PS_DELTA, 1)[0], t.rbits(ps + PS_VIEW, 1)[0]])
        out['yawclamp'] = []
        for _ in range(count):
            cap = self.rng.choice([45.0, 45.0, 30.0, 90.0, 0.0, 10.0])
            t.w32(DV_YAWCAP, t.fake_dvar(2, cap))
            delta, old, new = self.angle(), self.angle(), self.angle()
            direction, view, ddelta = self.angle(), self.angle(), self.angle()
            t.write(ps, b'\0' * 0x600)
            t.wf(ps + PS_PRONE_DIR, direction)
            t.wf(ps + PS_VIEW + 4, view)
            t.wf(ps + PS_DELTA + 4, ddelta)
            t.call(YAWCLAMP, [fb(delta), 0, fb(old), fb(new)], regs={'esi': ps})
            out['yawclamp'].append([fb(cap), fb(delta), fb(old), fb(new), fb(direction), fb(view), fb(ddelta),
                                    t.rbits(ps + PS_DELTA + 4, 1)[0], t.rbits(ps + PS_VIEW + 4, 1)[0]])
        out['ladderclamp'] = []
        for _ in range(count):
            cap = self.rng.choice([25.0, 30.0, 45.0, 60.0, 0.0])
            t.w32(DV_LADDER, t.fake_dvar(2, cap))
            lv = [f32(self.rng.uniform(-1, 1)), f32(self.rng.uniform(-1, 1))] if self.rng.random() > 0.05 else [0.0, 0.0]
            view, ddelta = self.angle(), self.angle()
            t.write(ps, b'\0' * 0x600)
            t.wf(ps + 0xb4, *lv)
            t.wf(ps + PS_VIEW + 4, view)
            t.wf(ps + PS_DELTA + 4, ddelta)
            t.call(LADDERCLAMP, [], regs={'esi': ps})
            out['ladderclamp'].append([fb(cap), [fb(c) for c in lv], fb(view), fb(ddelta),
                                       t.rbits(ps + PS_DELTA + 4, 1)[0], t.rbits(ps + PS_VIEW + 4, 1)[0]])
        import composites as C
        out['friction'] = []
        for _ in range(count):
            c = C.friction_case(self.rng)
            bits = C.friction_t6mp(self.t, c)
            out['friction'].append(C.friction_row(c) + [list(bits)])
        out['setdir'] = []
        for _ in range(count):
            c = C.setdir_case(self.rng)
            out['setdir'].append(C.setdir_row(c) + [C.setdir_t6mp(self.t, c)[0]])
        out['doslide'] = []
        for _ in range(count):
            c = C.doslide_case(self.rng)
            out['doslide'].append(C.doslide_row(c) + [list(C.doslide_t6mp(self.t, c))])
        out['capview'] = []
        for _ in range(count):
            c = C.capview_case(self.rng)
            out['capview'].append(C.capview_row(c) + [list(C.capview_t6mp(self.t, c))])
        out['flymove'] = []
        for _ in range(count):
            c = C.flymove_case(self.rng)
            out['flymove'].append(C.flymove_row(c) + [list(C.flymove_t6mp(self.t, c))])
        out['dmgscale'] = []
        for _ in range(count):
            c = C.dmgscale_case(self.rng)
            out['dmgscale'].append(C.dmgscale_row(c) + [db(C.dmgscale_t6mp(self.t, c))])
        out['pronepitch'] = []
        for _ in range(count):
            c = C.pronepitch_case(self.rng)
            out['pronepitch'].append(C.pronepitch_row(c) + [list(C.pronepitch_t6mp(self.t, c))])
        out['calcbob'] = []
        for _ in range(count):
            c = C.calcbob_case(self.rng)
            out['calcbob'].append(C.calcbob_row(c) + [C.calcbob_t6mp(self.t, c)])
        out['smooth'] = []
        for _ in range(count):
            c = C.smooth_case(self.rng)
            out['smooth'].append(C.smooth_row(c) + [list(C.smooth_t6mp(self.t, c))])
        out['airclip'] = []
        for _ in range(count):
            c = C.airclip_case(self.rng)
            out['airclip'].append(C.airclip_row(c) + [list(C.airclip_t6mp(self.t, c))])
        out['crashdmg'] = []
        for _ in range(count):
            c = C.crashdmg_case(self.rng)
            out['crashdmg'].append(C.crashdmg_row(c) + [C.crashdmg_t6mp(self.t, c)])
        out['dtpair'] = []
        for _ in range(count):
            c = C.dtpair_case(self.rng)
            out['dtpair'].append(C.dtpair_row(c) + [list(C.dtpair_t6mp(self.t, c))])
        out['dtpfric'] = []
        for _ in range(count):
            c = C.dtpfric_case(self.rng)
            out['dtpfric'].append(C.dtpfric_row(c) + [list(C.dtpfric_t6mp(self.t, c))])
        out['dtpstart'] = []
        for _ in range(count):
            c = C.dtpstart_case(self.rng)
            out['dtpstart'].append(C.dtpstart_row(c) + [list(C.dtpstart_t6mp(self.t, c))])
        out['sprintscale'] = []
        for _ in range(count):
            c = C.sprintscale_case(self.rng)
            out['sprintscale'].append(C.sprintscale_row(c) + [C.sprintscale_t6mp(self.t, c)])
        out['walk'] = []
        for _ in range(count):
            c = C.walk_case(self.rng)
            out['walk'].append(C.walk_row(c) + [list(C.walk_t6mp(self.t, c))])
        out['air'] = []
        for _ in range(count):
            c = C.air_case(self.rng, swim=False)
            out['air'].append(C.air_row(c) + [list(C.air_t6mp(self.t, c))])
        out['swim'] = []
        for _ in range(count):
            c = C.air_case(self.rng, swim=True)
            out['swim'].append(C.air_row(c) + [list(C.swim_t6mp(self.t, c))])
        out['dtpupdate'] = []
        for _ in range(count):
            c = C.dtpupdate_case(self.rng)
            out['dtpupdate'].append(C.dtpupdate_row(c) + [list(C.dtpupdate_t6mp(self.t, c))])
        out['dtpend'] = []
        for _ in range(count):
            c = C.dtpupdate_case(self.rng)
            out['dtpend'].append(C.dtpupdate_row(c) + [list(C.dtpend_t6mp(self.t, c))])
        return out

if __name__ == '__main__':
    count = int(sys.argv[1]) if len(sys.argv) > 1 else 6000
    data = Twin().run(count)
    path = os.path.join(HERE, 'Data', 'lanehc.json.gz')
    with gzip.open(path, 'wt') as f:
        json.dump(data, f, separators=(',', ':'))
    print({k: len(v) for k, v in data.items()}, '->', path)
