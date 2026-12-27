"""Differential oracle for the script-driven vehicle motion (Docs/T6VehiclePort.md, group 3; GVehicleMove*.cs).

Isolated t6mp routines run under unicorn (never the game) over random vehicle_t / VehicleDef states; the cases and
retail's results go to a file the hud suite `vehicle-move-oracle` replays bit for bit:

    python move_oracle.py Data/move_cases.vmo 60 7        (the committed fixture the suite finds by itself)
    python move_oracle.py <cases.bin> [cases-per-kind=300] [seed=1]
    set T6_VEHICLE_MOVE_ORACLE=<cases.bin>; BlackOps2CSharpTests hud <install> mp_raid vehicle-move-oracle

Kinds (t6mp address, convention):
  0 VEH_GetNewSpeedAndAccel      00707ac0  cdecl (veh, dt, hovering, speedScale, &newSpeed, &accelMax)
  1 VEH_UpdateMove_CheckStop     00861760  veh in eax, (dist); float in xmm0
  2 VEH_ClipVelocity             0085dc60  cdecl (in, normal, out)
  3 VEH_UpdateTiltForAcceleration 004b6530 cdecl (phys, def, vel, prevVel, maxAccel, scale)
  4 VEH_UpdateMoveToGoalAircraft 00865690  goalPos in eax, (origin out, ent)
  5 VEH_UpdateHover              00866750  ent in edi
  6 VEH_Update                   00866c60  ent in eax
  7 VEH_HandleHeliLockHeight     00687b40  cdecl (ent); int
  8 VEH_UpdateAvoidance          00860630  goal in eax, pos in edi, newGoalPos in esi, (radius, height)

Hooks: Scr_Notify (00415b40) is recorded and skipped, Scr_AddVector (0052c450) skipped, G_TraceCapsule (0057cc20)
answers "nothing hit" (fraction 1): the suite runs the same cases in open air above the map. scr_const is filled with
each member's index so that a notify records which name it sent.

File: "VMO1", u32 count; per case: u32 kind, u32 holdrand, vehicle_t[0x780], 12 x u32 def fields, 4 x u32 entity
fields, 40 x u32 args; then vehicle_t[0x780] after, 8 x u32 results, u32 return, u32 holdrand after, u32 notify count,
8 x u32 notifies (scr_const member index << 8 | parameter count).
"""
import os
import random
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'ViewOracle'))
from t6mp_image import T6mpImage  # noqa: E402
from unicorn import UC_HOOK_CODE  # noqa: E402
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_XMM0  # noqa: E402

VEH = 0x780
PHYS = 0x1b0
BG_VEHICLE_DEFS = 0x326abe8
SCR_CONST = 0x24e5588
HOLDRAND = 0xd51934
AVOID_NODES = 0x24a7dc8
NUM_AVOID_NODES = 0x24b4c48
HELI_PATCH_COUNT = 0x253130c
SCR_NOTIFY, SCR_ADDVECTOR, G_TRACECAPSULE = 0x415b40, 0x52c450, 0x57cc20
NARGS = 40


def fb(value):
    return struct.unpack('<I', struct.pack('<f', value))[0]


class Gen:
    def __init__(self, rng):
        self.rng = rng

    def f(self, lo, hi):
        return struct.unpack('<f', struct.pack('<f', self.rng.uniform(lo, hi)))[0]

    def pick(self, *choices):
        return self.rng.choice(choices)

    def vec(self, lo, hi):
        return [self.f(lo, hi) for _ in range(3)]

    def angle(self):
        return self.pick(self.f(-180, 180), self.f(0, 360), self.f(-720, 720))


def put(buf, offset, *values):
    struct.pack_into('<%df' % len(values), buf, offset, *values)


def puti(buf, offset, *values):
    struct.pack_into('<%di' % len(values), buf, offset, *values)


def random_vehicle(g, kind):
    """vehicle_t members the motion code reads; open air above the map (the suite traces the real world)."""
    v = bytearray(VEH)
    r = g.rng
    # pathPos: speed +0xc, angles +0x34
    put(v, 0xc, g.f(0, 1500))
    put(v, 0x34, g.angle(), g.angle(), g.angle())
    # phys
    put(v, PHYS + 0x00, g.f(-3000, 3000), g.f(-3000, 3000), g.f(20000, 30000))       # origin
    put(v, PHYS + 0x0c, g.f(-3000, 3000), g.f(-3000, 3000), g.f(20000, 30000))       # prevOrigin
    put(v, PHYS + 0x18, g.f(-40, 40), g.angle(), g.f(-40, 40))                        # angles
    put(v, PHYS + 0x24, g.f(-40, 40), g.angle(), g.f(-40, 40))                        # prevAngles
    put(v, PHYS + 0x30, g.f(10, 200), g.f(10, 200), g.f(10, 200))                     # maxAngleVel
    put(v, PHYS + 0x3c, g.f(5, 300), g.f(5, 300))                                     # yawAccel, yawDecel
    put(v, PHYS + 0x44, g.f(-200, -10), g.f(-200, -10), g.f(-120, 0))                 # mins
    put(v, PHYS + 0x50, g.f(10, 200), g.f(10, 200), g.f(10, 150))                     # maxs
    speed = g.pick(0.0, g.f(0, 5), g.f(0, 200), g.f(0, 1500))
    vel = g.vec(-1, 1)
    if r.random() < 0.08:
        vel = [0.0, 0.0, 0.0]
    put(v, PHYS + 0x5c, *[struct.unpack('<f', struct.pack('<f', c * speed))[0] for c in vel])   # vel
    put(v, PHYS + 0x68, *g.vec(-500, 500))                                            # bodyVel
    put(v, PHYS + 0x74, g.f(-90, 90), g.pick(0.0, g.f(-150, 150)), g.f(-90, 90))      # rotVel
    put(v, PHYS + 0x80, *g.vec(-300, 300))                                            # accel
    put(v, PHYS + 0xdc, g.f(-1, 1), g.f(-1, 1), 0.0)                                  # bodyTilt
    put(v, PHYS + 0x100, g.f(15000, 30000))                                           # heliLockHeight
    # flags: 1 ai move, 4 path goal, 0x2000 aircraft collision (8 needs an avoidance agent: not in these cases)
    flags = 0
    if r.random() < 0.6:
        flags |= 1
    if r.random() < 0.25:
        flags |= 4
    if r.random() < 0.4:
        flags |= 0x2000
    if r.random() < 0.3:
        flags |= 2
    puti(v, 0x2d0, flags)
    puti(v, 0x2d8, g.pick(1, 1, 1, 2, 0))                                             # moveState
    put(v, 0x340, g.pick(0.0, g.f(10, 400)), g.f(10, 300), g.f(5, 200))               # hover radius, speed, accel
    put(v, 0x34c, *g.vec(-200, 200))                                                  # hoverGoalPos
    puti(v, 0x4e4, g.pick(0, 0, 1, 1, 2))                                             # manualMode
    put(v, 0x4e8, g.f(0, 1500), g.f(5, 600), g.f(5, 600))                             # manualSpeed / Accel / Decel
    put(v, 0x4f4, g.pick(speed, speed, g.f(0, 1500), 0.0))                            # speed
    put(v, 0x500, g.f(0, 1))                                                          # turningAbility
    puti(v, 0x508, int(r.random() < 0.3), int(r.random() < 0.3), int(r.random() < 0.5), int(r.random() < 0.3))
    put(v, 0x538, g.angle())                                                          # targetYaw
    put(v, 0x53c, g.f(-3000, 3000), g.f(-3000, 3000), g.f(20000, 30000))              # goalPosition
    put(v, 0x548, g.angle(), g.pick(-1.0, g.angle()), g.f(0, 0.5))                    # goalYaw, prevGoalYaw, yawOverShoot
    puti(v, 0x554, int(r.random() < 0.2))                                             # yawSlowDown
    put(v, 0x644, g.pick(0.0, g.f(10, 600)))                                          # nearGoalNotifyDist
    return v


def random_def(g, kind):
    kinds = (6, 6, 6, 3) if kind != 3 else (6, 6, 3, 3, 4)
    return [g.pick(*kinds), fb(g.f(100, 1500)), fb(g.f(50, 800)), fb(g.f(10, 600)), fb(g.f(20, 300)), fb(g.f(20, 300)),
            fb(g.f(5, 45)), fb(g.f(5, 45)), fb(g.f(0, 2)), fb(g.f(0, 2)), int(g.rng.random() < 0.3), 0]


DEF_OFFSETS = (0x114, 0x118, 0x11c, 0x124, 0x128, 0x12c, 0x130, 0x14c, 0x150)


def main():
    out = sys.argv[1]
    per_kind = int(sys.argv[2]) if len(sys.argv) > 2 else 300
    rng = random.Random(int(sys.argv[3]) if len(sys.argv) > 3 else 1)
    g = Gen(rng)
    img = T6mpImage()
    for i in range(728):
        img.write(SCR_CONST + 2 * i, struct.pack('<H', i))
    notifies = []

    def hook(uc, address, size, unused):
        if address not in (SCR_NOTIFY, SCR_ADDVECTOR, G_TRACECAPSULE):
            return
        sp = uc.reg_read(UC_X86_REG_ESP)
        if address == SCR_NOTIFY:
            notifies.append((img.r32(sp + 8) & 0xffff) << 8 | (img.r32(sp + 12) & 0xff))
        elif address == G_TRACECAPSULE:
            trace = img.r32(sp + 4)
            img.write(trace, bytes(0x40))
            img.wf(trace + 0x10, 1.0)
        uc.reg_write(UC_X86_REG_EIP, img.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)

    img.uc.hook_add(UC_HOOK_CODE, hook, begin=SCR_NOTIFY, end=SCR_NOTIFY)
    img.uc.hook_add(UC_HOOK_CODE, hook, begin=SCR_ADDVECTOR, end=SCR_ADDVECTOR)
    img.uc.hook_add(UC_HOOK_CODE, hook, begin=G_TRACECAPSULE, end=G_TRACECAPSULE)

    veh = img.alloc(0x2260)
    vdef = img.alloc(0xa2c)
    ent = img.alloc(0x31c)
    scratch = img.alloc(0x100)
    img.w32(BG_VEHICLE_DEFS, vdef)
    img.w32(HELI_PATCH_COUNT, 0)
    blob = bytearray(b'VMO1' + struct.pack('<I', 0))
    count = 0
    for kind in range(9):
        for _ in range(per_kind):
            v = random_vehicle(g, kind)
            d = random_def(g, kind)
            seed = rng.getrandbits(32)
            ent_fields = [57 + rng.randrange(900), 2 if rng.random() < 0.25 else 0, 0x61, 0x2800491]
            args = [0] * NARGS
            if kind == 0:
                args[0:3] = [fb(g.pick(0.05, g.f(0, 0.05))), int(rng.random() < 0.3), fb(g.pick(1.0, g.f(0, 1)))]
                puti(v, 0x514, int(rng.random() < 0.4))
            elif kind == 1:
                args[0] = fb(g.pick(g.f(0, 50), g.f(0, 3000)))
            elif kind == 2:
                n = g.vec(-1, 1)
                length = sum(c * c for c in n) ** 0.5 or 1.0
                if rng.random() < 0.3:
                    n = [0.0, 0.0, 1.0]
                    length = 1.0
                args[0:3] = [fb(c) for c in g.vec(-800, 800)]
                args[3:6] = [fb(c / length) for c in n]
            elif kind == 3:
                args[0:3] = [fb(c) for c in g.vec(-800, 800)]
                args[3:6] = [fb(c) for c in g.vec(-800, 800)]
                args[6] = fb(g.f(1, 60))
                args[7] = fb(g.pick(1.0, g.f(0, 1)))
                if rng.random() < 0.5:      # a velocity change of the order of maxAccel
                    prev = struct.unpack('<3f', struct.pack('<3I', *args[3:6]))
                    put(v, PHYS + 0x5c, *[struct.unpack('<f', struct.pack('<f', p + g.f(-30, 30)))[0] for p in prev])
                    args[7] = fb(1.0)
            elif kind in (4, 5, 6, 7):
                if kind == 4:
                    goal = list(struct.unpack_from('<3f', v, 0x53c))
                    if rng.random() < 0.5:   # close to the goal: stop / goal / near-goal arms
                        origin = struct.unpack_from('<3f', v, PHYS)
                        goal = [struct.unpack('<f', struct.pack('<f', o + g.f(-40, 40)))[0] for o in origin]
                        if rng.random() < 0.3:
                            goal = [struct.unpack('<f', struct.pack('<f', o + g.f(-1.5, 1.5)))[0] for o in origin]
                    args[0:3] = [fb(c) for c in goal]
                    puti(v, 0x514, int(rng.random() < 0.3))
                if kind == 5:
                    puti(v, 0x2d8, 2)
                    if rng.random() < 0.5:   # close to the hover goal: a new hover offset is drawn
                        origin = struct.unpack_from('<3f', v, PHYS)
                        hover = struct.unpack_from('<3f', v, 0x34c)
                        put(v, 0x53c, *[struct.unpack('<f', struct.pack('<f', o - h + g.f(-3, 3)))[0] for o, h in zip(origin, hover)])
                if kind == 6:
                    d[0] = g.pick(6, 3, 4, 0)
                    flags = struct.unpack_from('<i', v, 0x2d0)[0] & ~0x1000
                    puti(v, 0x2d0, flags)
            elif kind == 8:
                origin = struct.unpack_from('<3f', v, PHYS)
                goal = [struct.unpack('<f', struct.pack('<f', origin[0] + g.f(-4000, 4000)))[0],
                        struct.unpack('<f', struct.pack('<f', origin[1] + g.f(-4000, 4000)))[0],
                        struct.unpack('<f', struct.pack('<f', origin[2] + g.f(-500, 500)))[0]]
                args[0:3] = [fb(c) for c in goal]
                args[3] = fb(g.f(50, 400))
                args[4] = fb(g.f(30, 200))
                nodes = rng.randrange(0, 5)
                args[5] = nodes
                for i in range(nodes):
                    t = rng.random()
                    node = [origin[0] + (goal[0] - origin[0]) * t + g.f(-500, 500), origin[1] + (goal[1] - origin[1]) * t + g.f(-500, 500),
                            origin[2] + g.f(-3000, 500), g.f(100, 800), g.f(200, 4000)]
                    args[6 + i * 5:11 + i * 5] = [fb(struct.unpack('<f', struct.pack('<f', c))[0]) for c in node]
            lock_offset = fb(g.pick(0.0, g.f(-200, 200)))
            args[NARGS - 1] = lock_offset

            # ---- stage ----
            img.write(veh, bytes(0x2260))
            img.write(veh, bytes(v))
            img.w32(veh + 0x1240, lock_offset)
            img.write(vdef, bytes(0xa2c))
            img.write(vdef + 4, struct.pack('<H', d[0]))
            for offset, value in zip(DEF_OFFSETS, d[1:10]):
                img.w32(vdef + offset, value)
            img.w32(vdef + 0x4f8, d[10])
            img.w32(vdef + 0x4b0, d[11])
            img.write(ent, bytes(0x31c))
            img.w32(ent, ent_fields[0])
            img.write(ent + 0x90, bytes([ent_fields[1]]))
            img.write(ent + 0x174, bytes([ent_fields[2]]))
            img.w32(ent + 0x198, ent_fields[3])
            img.w32(ent + 0x168, veh)
            img.w32(HOLDRAND, seed)
            img.w32(NUM_AVOID_NODES, 0)
            img.write(scratch, bytes(0x100))
            del notifies[:]
            results = [0] * 8
            ret = 0

            if kind == 0:
                img.call(0x707ac0, [veh, args[0], args[1], args[2], scratch, scratch + 4])
                results[0:2] = img.rbits(scratch, 2)
            elif kind == 1:
                img.call(0x861760, [args[0]], regs={'eax': veh})
                results[0] = img.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff
            elif kind == 2:
                img.write(scratch, struct.pack('<6I', *args[0:6]))
                img.call(0x85dc60, [scratch, scratch + 12, scratch + 24])
                results[0:3] = img.rbits(scratch + 24, 3)
            elif kind == 3:
                img.write(scratch, struct.pack('<6I', *args[0:6]))
                img.call(0x4b6530, [veh + PHYS, vdef, scratch, scratch + 12, args[6], args[7]])
            elif kind == 4:
                img.write(scratch, struct.pack('<3I', *args[0:3]))
                img.call(0x865690, [scratch + 0x20, ent], regs={'eax': scratch})
                results[0:3] = img.rbits(scratch + 0x20, 3)
            elif kind == 5:
                img.call(0x866750, [], regs={'edi': ent})
            elif kind == 6:
                img.call(0x866c60, [], regs={'eax': ent})
            elif kind == 7:
                ret = img.call(0x687b40, [ent])
            elif kind == 8:
                for i in range(args[5]):
                    img.write(AVOID_NODES + i * 0x14, struct.pack('<5I', *args[6 + i * 5:11 + i * 5]))
                img.w32(NUM_AVOID_NODES, args[5])
                img.write(scratch, struct.pack('<3I', *args[0:3]))
                img.write(scratch + 0x20, struct.pack('<3I', *args[0:3]))
                img.call(0x860630, [args[3], args[4]], regs={'eax': scratch, 'edi': veh + PHYS, 'esi': scratch + 0x20})
                results[0:3] = img.rbits(scratch + 0x20, 3)

            blob += struct.pack('<II', kind, seed) + bytes(v)
            blob += struct.pack('<12I', *d) + struct.pack('<4I', *ent_fields) + struct.pack('<%dI' % NARGS, *args)
            blob += img.read(veh, VEH) + struct.pack('<8I', *results) + struct.pack('<II', ret & 0xffffffff, img.r32(HOLDRAND))
            sent = notifies[:8]
            blob += struct.pack('<I', len(notifies)) + struct.pack('<8I', *(sent + [0] * (8 - len(sent))))
            count += 1
    struct.pack_into('<I', blob, 4, count)
    open(out, 'wb').write(blob)
    print('%d cases -> %s' % (count, out))


if __name__ == '__main__':
    main()
