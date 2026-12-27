"""Image authority: the same isolated routines run on BOTH retail images, the dedicated server (CoDMPServer_s_PC.exe)
and the client (t6mp.exe), over the same random inputs, to measure how far their compiled arithmetic diverges. The listen
server the game ships runs t6mp's compile; the dedicated server image is the symbolised one the lanes were ported from.

  python image_authority.py [count]       prints one line per routine: cases, bit-identical rate, differing cases, max error

t6mp counterparts (found by constant signature, confirmed by the disassembly in each case):
  AngleNormalize360 0x0062c920  AngleSubtract 0x006801b0  vectoyaw 0x005d9310  vectoangles 0x005cd2a0
  PitchForYawOnNormal 0x004cdb10  AddLeanToPosition 0x0062d670  PM_CalcPlayerPitch 0x00942900
  PM_UpdateViewAngles_Clamp 0x00942d10  _ProneYawClamp 0x00942f60  _PronePitchClamp 0x009430d0
"""
import math
import os
import random
import struct
import sys

os.environ.setdefault('T6MP_EXE', r'E:\GudStuff\t6mp.exe')
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, '..', 'ViewOracle'))
from h_oracle import (Oracle, fb, f32, db, NORM360, ANGSUB, VECYAW, VECANGLES, PYAW, LEAN, CALCPITCH, CLAMP, PITCHCLAMP,  # noqa: E402
                      YAWCLAMP, DV_PITCH_UP, DV_PITCH_DOWN, DV_YAWCAP, PS_DELTA, PS_VIEW, PS_PRONE_DIR, PS_PRONE_TORSO, PS_SIZE)
from t6mp_image import T6mpImage  # noqa: E402
from unicorn.x86_const import UC_X86_REG_FP0, UC_X86_REG_FPSW  # noqa: E402

T_NORM360, T_ANGSUB, T_VECYAW, T_VECANGLES, T_PYAW, T_LEAN = 0x0062c920, 0x006801b0, 0x005d9310, 0x005cd2a0, 0x004cdb10, 0x0062d670
T_CALCPITCH, T_CLAMP, T_YAWCLAMP, T_PITCHCLAMP = 0x00942900, 0x00942d10, 0x00942f60, 0x009430d0
T_DV_UP, T_DV_DOWN, T_DV_YAWCAP = 0x0324d660, 0x0324d60c, 0x0324f878


def circ(a, b):
    """Circular difference of two angles in degrees (tiny when 359.99997 meets 0)."""
    d = abs(a - b) % 360.0
    return min(d, 360.0 - d)


class Stat:
    def __init__(self, name, circular=False):
        self.name, self.circular = name, circular
        self.n = self.same = 0
        self.worst = 0.0
        self.examples = []

    def add(self, a, b, ctx=None):
        self.n += 1
        ba = struct.pack('<d', a) if isinstance(a, float) else None
        if (a == b) or (a != a and b != b):
            self.same += 1
            return
        d = circ(a, b) if self.circular else abs(a - b)
        if d > self.worst:
            self.worst = d
        if len(self.examples) < 2:
            self.examples.append((a, b, ctx))

    def line(self):
        diff = self.n - self.same
        return '%-34s %6d cases  %6.2f%% differ  max |error| %.3g' % (self.name, self.n, 100.0 * diff / max(self.n, 1), self.worst)


class Authority:
    def __init__(self, natural=False):
        self.s = Oracle()
        if natural:
            # The distribution of real play: any angle a view or a surface can have, unit-length directions, no edge cases.
            rng = self.s.rng
            self.s.angle = lambda: f32(rng.uniform(-360.0, 720.0))
            self.s.vec = lambda: [f32(c / (sum(d * d for d in v) ** 0.5)) for v in [[rng.gauss(0, 1) for _ in range(3)]] for c in v]
        self.t = T6mpImage()
        self.rng = self.s.rng

    def t_st0(self):
        return self.t.st0()

    def t_xmm0(self):
        return struct.unpack('<f', struct.pack('<I', self.t.uc.reg_read(__import__('unicorn.x86_const', fromlist=['x']).UC_X86_REG_XMM0) & 0xffffffff))[0]

    def run(self, count):
        s, t = self.s, self.t
        simg = s.img
        stats = []

        st = Stat('AngleNormalize360', True); stats.append(st)
        for _ in range(count):
            a = s.angle()
            simg.call(NORM360, xmm={0: fb(a)})
            sv = struct.unpack('<f', struct.pack('<I', s.xmm0_bits()))[0]
            t.call(T_NORM360, [fb(a)])
            tv = f32(t.st0())
            st.add(sv, tv, a)

        st = Stat('AngleSubtract (x87 value)', True); stats.append(st)
        for _ in range(count):
            a1, a2 = s.angle(), s.angle()
            simg.call(ANGSUB, args=[fb(a2)], xmm={0: fb(a1)})
            sv = s.st0()
            t.call(T_ANGSUB, [fb(a1), fb(a2)])
            tv = t.st0()
            st.add(sv, tv, (a1, a2))

        st = Stat('vectoyaw', True); stats.append(st)
        scratch_s, scratch_t = simg.alloc(64), t.alloc(64)
        for _ in range(count):
            v = s.vec()[:2]
            simg.wf(scratch_s, *v)
            simg.call(VECYAW, ecx=scratch_s)
            sv = struct.unpack('<f', struct.pack('<I', s.xmm0_bits()))[0]
            t.wf(scratch_t, *v)
            t.call(T_VECYAW, [scratch_t])
            tv = f32(t.st0())
            st.add(sv, tv, v)

        sp = Stat('vectoangles pitch (= vectopitch)', True); sy = Stat('vectoangles yaw', True); stats += [sp, sy]
        dst_s, dst_t = simg.alloc(16), t.alloc(16)
        for _ in range(count):
            v = s.vec()
            simg.wf(scratch_s, *v)
            simg.wf(dst_s, 7.0, 7.0, 7.0)
            simg.call(VECANGLES, regs={'esi': scratch_s, 'edi': dst_s})
            so = simg.rf(dst_s, 3) if hasattr(simg, 'rf') else list(struct.unpack('<3f', simg.read(dst_s, 12)))
            t.wf(scratch_t, *v)
            t.wf(dst_t, 7.0, 7.0, 7.0)
            t.call(T_VECANGLES, [scratch_t, dst_t])
            to = t.rf(dst_t, 3)
            sp.add(so[0], to[0], v)
            sy.add(so[1], to[1], v)

        st = Stat('PitchForYawOnNormal', True); stats.append(st)
        for _ in range(count):
            yaw, n = s.angle(), s.vec()
            simg.wf(scratch_s, *n)
            simg.call(PYAW, xmm={0: fb(yaw)}, regs={'edx': scratch_s})
            sv = struct.unpack('<f', struct.pack('<I', s.xmm0_bits()))[0]
            t.wf(scratch_t, *n)
            t.call(T_PYAW, [fb(yaw), scratch_t])
            tv = f32(t.st0())
            st.add(sv, tv, (yaw, n))

        st = Stat('AddLeanToPosition (position)'); stats.append(st)
        for _ in range(count):
            pos = [f32(self.rng.uniform(-3000, 3000)) for _ in range(3)]
            yaw = s.angle()
            lean = self.rng.choice([1.0, -1.0, 0.5, -0.5, f32(self.rng.uniform(-1, 1)), f32(self.rng.uniform(-1, 1)), 0.999])
            simg.wf(scratch_s, *pos)
            simg.call(LEAN, args=[fb(yaw), fb(lean), fb(16.0), fb(20.0)], regs={'esi': scratch_s})
            so = list(struct.unpack('<3f', simg.read(scratch_s, 12)))
            t.wf(scratch_t, *pos)
            t.call(T_LEAN, [scratch_t, fb(yaw), fb(lean), fb(16.0), fb(20.0)])
            to = t.rf(scratch_t, 3)
            for a, b in zip(so, to):
                st.add(a, b, (pos, yaw, lean))

        st = Stat('PM_CalcPlayerPitch', True); stats.append(st)
        ps_s, pml_s = simg.alloc(PS_SIZE), simg.alloc(0x100)
        ps_t, pml_t = t.alloc(PS_SIZE), t.alloc(0x100)
        for _ in range(count):
            yaw, n = s.angle(), s.vec()
            walking = self.rng.choice([1, 1, 1, 0])
            simg.wf(ps_s + 0x1fc, yaw); simg.w32(pml_s + 0x30, walking); simg.wf(pml_s + 0x40, *n)
            simg.call(CALCPITCH, ecx=pml_s, regs={'eax': ps_s})
            sv = f32(s.st0())
            t.wf(ps_t + 0x1fc, yaw); t.w32(pml_t + 0x30, walking); t.wf(pml_t + 0x40, *n)
            t.call(T_CALCPITCH, [], regs={'eax': ps_t, 'esi': pml_t})
            tv = self.t_xmm0()
            st.add(sv, tv, (yaw, walking, n))

        # PM_UpdateViewAngles_Clamp: the usercmd angle plus delta, wrapped, pitch-limited. Both dvars equal so the
        # unknown up/down mapping of the t6mp globals does not matter.
        sd, sv_ = Stat('Clamp: delta_angles', True), Stat('Clamp: viewangles', True); stats += [sd, sv_]
        cmd_s, cmd_t = simg.alloc(0x100), t.alloc(0x100)
        for _ in range(count):
            lim = self.rng.choice([85.0, 60.0, 30.0, 90.0])
            t.w32(T_DV_UP, t.fake_dvar(2, lim))
            t.w32(T_DV_DOWN, t.fake_dvar(2, lim))
            s.dvar(DV_PITCH_UP, lim)
            s.dvar(DV_PITCH_DOWN, lim)
            angles = [self.rng.randint(0, 65535), self.rng.randint(0, 65535)]
            delta = [s.angle(), s.angle()]
            for img, ps, cmd in ((simg, ps_s, cmd_s), (t, ps_t, cmd_t)):
                img.write(ps, b'\0' * 0x600)
                img.write(ps + PS_DELTA, struct.pack('<2f', *delta))
                img.write(cmd + 0xc, struct.pack('<ii', *angles))
            simg.call(CLAMP, args=[cmd_s, 0], regs={'edi': ps_s})
            t.call(T_CLAMP, [], regs={'esi': ps_t, 'edi': cmd_t})
            so_d = struct.unpack('<2f', simg.read(ps_s + PS_DELTA, 8)); to_d = struct.unpack('<2f', t.read(ps_t + PS_DELTA, 8))
            so_v = struct.unpack('<2f', simg.read(ps_s + PS_VIEW, 8)); to_v = struct.unpack('<2f', t.read(ps_t + PS_VIEW, 8))
            for a, b in zip(so_d, to_d):
                sd.add(a, b, (lim, angles, delta))
            for a, b in zip(so_v, to_v):
                sv_.add(a, b, (lim, angles, delta))

        st = Stat('PronePitchClamp (view pitch)', True); sd2 = Stat('PronePitchClamp (delta pitch)', True); stats += [st, sd2]
        for _ in range(count):
            torso, view, delta = s.angle(), s.angle(), s.angle()
            for img, ps in ((simg, ps_s), (t, ps_t)):
                img.write(ps, b'\0' * 0x600)
                img.wf(ps + PS_PRONE_TORSO, torso); img.wf(ps + PS_VIEW, view); img.wf(ps + PS_DELTA, delta)
            simg.call(PITCHCLAMP, regs={'esi': ps_s})
            t.call(T_PITCHCLAMP, [], regs={'esi': ps_t})
            st.add(struct.unpack('<f', simg.read(ps_s + PS_VIEW, 4))[0], struct.unpack('<f', t.read(ps_t + PS_VIEW, 4))[0], (torso, view, delta))
            sd2.add(struct.unpack('<f', simg.read(ps_s + PS_DELTA, 4))[0], struct.unpack('<f', t.read(ps_t + PS_DELTA, 4))[0], (torso, view, delta))

        st = Stat('ProneYawClamp (view yaw)', True); sd3 = Stat('ProneYawClamp (delta yaw)', True); stats += [st, sd3]
        for _ in range(count):
            cap = self.rng.choice([45.0, 30.0, 90.0, 10.0])
            s.dvar(DV_YAWCAP, cap)
            t.w32(T_DV_YAWCAP, t.fake_dvar(2, cap))
            delta, old, new = s.angle(), s.angle(), s.angle()
            direction, view, ddelta = s.angle(), s.angle(), s.angle()
            for img, ps in ((simg, ps_s), (t, ps_t)):
                img.write(ps, b'\0' * 0x600)
                img.wf(ps + PS_PRONE_DIR, direction); img.wf(ps + PS_VIEW + 4, view); img.wf(ps + PS_DELTA + 4, ddelta)
            simg.call(YAWCLAMP, args=[fb(delta), 0, fb(old), fb(new)], regs={'esi': ps_s})
            t.call(T_YAWCLAMP, [fb(delta), 0, fb(old), fb(new)], regs={'esi': ps_t})
            st.add(struct.unpack('<f', simg.read(ps_s + PS_VIEW + 4, 4))[0], struct.unpack('<f', t.read(ps_t + PS_VIEW + 4, 4))[0], (cap, delta, direction, view))
            sd3.add(struct.unpack('<f', simg.read(ps_s + PS_DELTA + 4, 4))[0], struct.unpack('<f', t.read(ps_t + PS_DELTA + 4, 4))[0], (cap, delta, direction, view, ddelta))
        return stats


if __name__ == '__main__':
    count = int(sys.argv[1]) if len(sys.argv) > 1 and sys.argv[1].isdigit() else 5000
    natural = '--natural' in sys.argv
    stats = Authority(natural).run(count)
    print('server image (CoDMPServer_s_PC.exe) vs client image (t6mp.exe), %d %s cases per routine' % (
        count, 'natural-distribution' if natural else 'edge-heavy random'))
    for st in stats:
        print(st.line())
        for a, b, ctx in st.examples:
            print('      e.g. server %r  t6mp %r  from %r' % (a, b, ctx))
