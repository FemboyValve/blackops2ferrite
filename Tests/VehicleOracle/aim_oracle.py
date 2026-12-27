"""Differential oracle for the vehicle turret / gunner aim and body maths (Docs/T6VehiclePort.md, group 4;
GVehicleAim.cs, GVehicleWeapons.cs, GSpawnLibm.cs).

Isolated t6mp routines run under unicorn (never the game) over random vehicle_t / VehicleDef / entity states; the cases
and retail's results go to a file the hud suite `vehicle-aim-oracle` replays bit for bit:

    python aim_oracle.py Data/aim_cases.vao 60 11        (the committed fixture the suite finds by itself)
    python aim_oracle.py <cases.bin> [cases-per-kind=300] [seed=1]
    set T6_VEHICLE_AIM_ORACLE=<cases.bin>; BlackOps2CSharpTests hud <install> mp_raid vehicle-aim-oracle

Kinds (t6mp address, convention):
  0 AngleNormalize180            004def60  cdecl (angle); st0
  1 __libm_sse2_sinf             00a742b4  x in xmm0; xmm0
  2 BG_CalculateRotorArms        00417df0  cdecl (def, velocity, angles, angVelocity, s, scale)
  3 VEH_JoltBody                 00674b20  cdecl (ent, dir, intensity, speedFrac, decel)
  4 VEH_UpdateBody               00860270  ent in edi, (def)
  5 VEH_UpdateAim                0085ef00  cdecl (ent)
  6 VEH_UpdateGunnerAim          0085f950  gunner in esi, (ent)

Hooks: Scr_Notify (00415b40) is recorded and skipped, Scr_AddInt (00523b50) skipped; the bone readers
G_DObjGetWorldBoneIndexPos (00693470) and G_DObjGetWorldBoneIndexMatrix (0041d1f0) answer the case's barrel position
and turret base matrix (the suite feeds the port the same through its bone seam); SV_FX_GetVisibility (00466730)
answers 1 and the locational trace (0058fc10) "nothing hit": the suite runs the same cases in open air above the map.
scr_const is filled with each member's index so that a notify records which name it sent.

File: "VAO1", u32 count; per case: u32 kind, u32 gunner, 16 x u32 args, u32 write count, the writes (4 x u32: region,
index, offset | size << 24, value; regions 0 the vehicle's entity, 1 g_entities[index], 2 that entity's client,
3 the VehicleDef, 4 the gunner weapon's arcs: offset 0..3 = leftArc, rightArc, topArc, bottomArc, 5 the dvar
vehLockTurretToPlayerView), vehicle_t[0x780], 3 floats barrel position, 12 floats base matrix; then vehicle_t[0x780]
after, the entity's bytes 0x54..0x74 after, 4 x u32 results, u32 notify count, 8 x u32 notifies (scr_const member
index << 8 | parameter count).
"""
import math
import os
import random
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'ViewOracle'))
from t6mp_image import T6mpImage  # noqa: E402
from unicorn import UC_HOOK_CODE  # noqa: E402
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_XMM0  # noqa: E402

VEH = 0x780
PHYS = 0x1b0
BG_VEHICLE_DEFS = 0x326abe8
BG_WEAPON_VARIANTS = 0x326dd88
SCR_CONST = 0x24e5588
G_ENTITIES = 0x21ef7c0
ENT_SIZE = 0x31c
DVAR_LOCK_TURRET = 0x324d62c
SCR_NOTIFY, SCR_ADDINT = 0x415b40, 0x523b50
BONE_POS, BONE_MATRIX, FX_VISIBILITY, LOCATIONAL_TRACE = 0x693470, 0x41d1f0, 0x466730, 0x58fc10
TARGET_ENT, PLAYER_ENT, CLIENT_TARGET_ENT = 40, 1, 0
NARGS = 16


def f32(value):
    return struct.unpack('<f', struct.pack('<f', value))[0]


def fb(value):
    return struct.unpack('<I', struct.pack('<f', value))[0]


class Gen:
    def __init__(self, rng):
        self.rng = rng

    def f(self, lo, hi):
        return f32(self.rng.uniform(lo, hi))

    def pick(self, *choices):
        return self.rng.choice(choices)

    def vec(self, lo, hi):
        return [self.f(lo, hi) for _ in range(3)]

    def angle(self):
        return self.pick(self.f(-180, 180), self.f(0, 360), self.f(-720, 720))

    def chance(self, p):
        return self.rng.random() < p


def put(buf, offset, *values):
    struct.pack_into('<%df' % len(values), buf, offset, *values)


def puti(buf, offset, *values):
    struct.pack_into('<%di' % len(values), buf, offset, *values)


def axis(pitch, yaw, roll):
    """AnglesToAxis rows (forward, left, up) of a rotation, for a case's base matrix (any matrix is a fair input)."""
    p, y, r = (math.radians(a) for a in (pitch, yaw, roll))
    sp, cp, sy, cy, sr, cr = math.sin(p), math.cos(p), math.sin(y), math.cos(y), math.sin(r), math.cos(r)
    forward = [cp * cy, cp * sy, -sp]
    right = [-sr * sp * cy + cr * sy, -sr * sp * sy - cr * cy, -sr * cp]
    up = [cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp]
    return [f32(c) for c in forward + [-c for c in right] + up]


class Case:
    def __init__(self, kind):
        self.kind = kind
        self.gunner = 0
        self.args = [0] * NARGS
        self.writes = []
        self.veh = bytearray(VEH)
        self.barrel = [0.0, 0.0, 0.0]
        self.matrix = [1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0]
        puti(self.veh, 0x518, 0x3ff)
        for seat in range(11):
            puti(self.veh, 0x724 + seat * 4, 0x3ff)
        for gunner in range(4):
            puti(self.veh, 0x594 + gunner * 0x2c + 8, 0x3ff)
        for bone in range(0x660, 0x720, 4):
            puti(self.veh, bone, -1)

    def w(self, region, index, offset, size, value):
        self.writes.append((region, index, offset | size << 24, value & 0xffffffff))

    def ent(self, offset, size, value):
        self.w(0, 0, offset, size, value)

    def other(self, index, offset, size, value):
        self.w(1, index, offset, size, value)

    def client(self, index, offset, size, value):
        self.w(2, index, offset, size, value)

    def vdef(self, offset, size, value):
        self.w(3, 0, offset, size, value)


def phys_angles(g, c):
    put(c.veh, PHYS + 0x18, g.f(-40, 40), g.angle(), g.f(-40, 40))
    yaw = struct.unpack_from('<f', c.veh, PHYS + 0x1c)[0]
    put(c.veh, PHYS + 0x24, g.f(-40, 40), g.pick(yaw, f32(yaw + g.f(-8, 8))), g.f(-40, 40))


def player(g, c, index, vehicle_pos):
    c.client(index, 0x478, 4, vehicle_pos)
    for i, a in enumerate((g.f(-80, 80), g.angle(), 0.0)):
        c.client(index, 0x1f8 + i * 4, 4, fb(a))
    c.client(index, 0x90, 4, fb(g.pick(0.0, 0.0, 0.0, 0.5)))                       # leanf
    c.client(index, 0xfc, 4, g.pick(0, 0, 0, 0x10000))                            # eFlags
    for i, v in enumerate(g.vec(-300, 300)):
        c.client(index, 0x34 + i * 4, 4, fb(v))                                   # velocity


def target_point(g, c):
    direction = g.vec(-1, 1)
    if g.chance(0.25):
        direction[2] = g.f(-0.2, 0.2)
    distance = g.pick(g.f(50, 400), g.f(400, 3000), g.f(400, 3000))
    return [f32(b + d * distance) for b, d in zip(c.barrel, direction)]


def make_aim(g):
    c = Case(5)
    phys_angles(g, c)
    c.barrel = [g.f(-3000, 3000), g.f(-3000, 3000), g.f(20000, 30000)]
    c.matrix = axis(g.f(-30, 30), g.angle(), g.f(-30, 30)) + [f32(b + g.f(-40, 40)) for b in c.barrel]
    puti(c.veh, 0x504, int(not g.chance(0.08)))                                    # hasTarget
    puti(c.veh, 0x2dc + 0x20, g.pick(0, 1, 2))                                     # turret.turretState
    put(c.veh, 0x2dc + 0x14, g.pick(0.0, 0.0, g.f(0.5, 30)))                       # turret.turretOnTargetRange
    put(c.veh, 0x300, g.pick(1.0, 1.0, g.f(0.2, 3)))                               # turretRotScale
    puti(c.veh, 0x674, -1 if g.chance(0.05) else 35)                               # boneIndex.barrel
    puti(c.veh, 0x670, -1 if g.chance(0.4) else 3)                                 # boneIndex.turret_base
    puti(c.veh, 0x720, g.pick(0, -1, 5))                                           # turretHitNum
    point = target_point(g, c)
    kind = g.pick(0, 0, 0, 1, 2)
    if kind == 0:
        put(c.veh, 0x520, *point)
        if g.chance(0.3):
            put(c.veh, 0x52c, *g.vec(-50, 50))                                     # an offset a vector target ignores
    else:
        index = TARGET_ENT if kind == 1 else CLIENT_TARGET_ENT
        puti(c.veh, 0x518, index)
        offset = g.pick([0.0, 0.0, 0.0], [0.0, 0.0, g.f(20, 70)], g.vec(-30, 30))
        put(c.veh, 0x52c, *offset)
        for i in range(3):
            c.other(index, 0x134 + i * 4, 4, fb(f32(point[i] - offset[i])))
        c.other(index, 0, 4, index)
        c.other(index, 0x154, 4, 1 if kind == 2 else 0)                            # client: the entity's own client slot
        if kind == 2:
            player(g, c, index, 0)
    c.ent(0x1a8, 4, 0 if g.chance(0.06) else 100)                                  # health
    c.ent(0x15c, 4, int(g.chance(0.5)))                                            # sentient (only tested against 0)
    c.ent(0x70, 2, g.rng.randrange(-0x4000, 0x4000) if g.chance(0.8) else g.rng.randrange(-0x8000, 0x8000))   # gunYaw
    c.ent(0x6e, 2, g.rng.randrange(-0x2000, 0x2000) if g.chance(0.8) else g.rng.randrange(-0x8000, 0x8000))   # gunPitch
    owner = g.chance(0.4)
    c.ent(0x14c, 2, PLAYER_ENT + 1 if owner else 0)
    c.other(PLAYER_ENT, 0x154, 4, 1)
    player(g, c, PLAYER_ENT, g.pick(0, 0, 1))
    c.vdef(4, 2, g.pick(6, 6, 2, 0, 3))                                            # type
    c.vdef(8, 4, int(g.chance(0.3)))                                               # remoteControl
    c.vdef(0x190, 4, fb(g.pick(g.f(10, 120), g.f(10, 360), 1000.0)))               # turretRotRate
    for i in range(4):
        c.vdef(0x170 + i * 4, 4, fb(g.pick(g.f(0, 180), g.f(5, 60), 180.0)))       # turretViewLimits
    c.vdef(0x198, 4, int(g.chance(0.3)))                                           # turretLockTurretToPlayerView
    c.vdef(0x62c, 1, int(g.chance(0.1)))                                           # nitrousVehParams.m_drive_on_walls
    c.w(5, 0, 0, 1, int(g.chance(0.25)))                                           # vehLockTurretToPlayerView
    return c


def make_gunner_aim(g):
    c = Case(6)
    c.gunner = gunner = g.rng.randrange(4)
    phys_angles(g, c)
    c.barrel = [g.f(-3000, 3000), g.f(-3000, 3000), g.f(20000, 30000)]
    turret = 0x35c + gunner * 0x24
    puti(c.veh, turret + 0x20, g.pick(0, 1, 2))
    put(c.veh, turret + 0x14, g.pick(0.0, 0.0, g.f(0.5, 30)))
    puti(c.veh, 0x688 + gunner * 16 + 4, -1 if g.chance(0.05) else 36)             # the gunner's barrel bone
    target = 0x594 + gunner * 0x2c
    puti(c.veh, target, int(g.chance(0.6)))                                        # valid
    point = target_point(g, c)
    if g.chance(0.6):
        put(c.veh, target + 0x10, *point)
        if g.chance(0.3):
            put(c.veh, target + 0x1c, *g.vec(-50, 50))
    else:
        puti(c.veh, target + 8, TARGET_ENT)
        offset = g.pick([0.0, 0.0, 0.0], [0.0, 0.0, g.f(20, 70)], g.vec(-30, 30))
        put(c.veh, target + 0x1c, *offset)
        for i in range(3):
            c.other(TARGET_ENT, 0x134 + i * 4, 4, fb(f32(point[i] - offset[i])))
    c.ent(0x1a8, 4, 0 if g.chance(0.06) else 100)
    for i in range(4):
        c.ent(0x5c + i * 4, 2, g.rng.randrange(-0x2000, 0x2000))                   # gunnerAngles[i] pitch
        c.ent(0x5e + i * 4, 2, g.rng.randrange(-0x8000, 0x8000))                   # yaw
    driver_gun = g.pick(-1, -1, gunner, gunner, (gunner + 1) & 3)
    c.vdef(0xec, 4, driver_gun)
    c.vdef(0x1b4, 4, fb(g.pick(g.f(10, 200), g.f(10, 200), 0.0)))                  # gunnerRotRate
    for i in range(8):
        c.vdef(0x1b8 + i * 4, 4, fb(g.pick(0.0, g.f(-30, 30))))                    # gunnerRestAngles
    for i in range(4):
        c.vdef(0x1ac + i * 2, 2, 1)                                                # gunnerWeaponIndex
    c.w(4, 0, 0, 4, fb(g.f(5, 120)))
    c.w(4, 0, 1, 4, fb(g.f(5, 120)))
    c.w(4, 0, 2, 4, fb(g.f(5, 60)))
    c.w(4, 0, 3, 4, fb(g.f(5, 60)))
    c.other(PLAYER_ENT, 0x154, 4, 1)
    player(g, c, PLAYER_ENT, gunner + 1)
    seated = g.pick(0, 0, 1, 2)
    if seated == 1:
        puti(c.veh, 0x724 + (gunner + 1) * 4, PLAYER_ENT)
    elif seated == 2:
        puti(c.veh, 0x724, PLAYER_ENT)                                             # the driver (the driver-controlled gun)
    return c


def make(g, kind):
    if kind == 5:
        return make_aim(g)
    if kind == 6:
        return make_gunner_aim(g)
    c = Case(kind)
    if kind == 0:
        c.args[0] = fb(g.pick(g.angle(), g.f(-100000, 100000), 180.0, -180.0, 540.0, 0.0, g.f(-1, 1)))
    elif kind == 1:
        c.args[0] = fb(g.pick(g.f(-7, 7), g.f(-8000, 8000), g.f(-0.001, 0.001), 0.0, f32(math.pi), g.f(-1e-20, 1e-20), g.f(-400, 400)))
    elif kind == 2:
        put(c.veh, PHYS + 0x18, g.f(-40, 40), g.angle(), g.f(-40, 40))
        speed = g.pick(0.0, g.f(0, 300), g.f(0, 2000))
        put(c.veh, PHYS + 0x5c, *[f32(v * speed) for v in g.vec(-1, 1)])
        put(c.veh, PHYS + 0x74, g.f(-90, 90), g.pick(0.0, g.f(-300, 300)), g.f(-90, 90))
        c.vdef(0x124, 4, fb(g.f(20, 400)))                                         # rotRate
        c.vdef(0x114, 4, fb(g.f(100, 1500)))                                       # maxSpeed
        c.vdef(0x500, 4, fb(g.f(0, 45)))                                           # maxRotorArmMovementAngle
        c.vdef(0x504, 4, fb(g.f(0, 45)))                                           # maxRotorArmRotationAngle
        c.args[0] = fb(g.pick(1.0, -0.1, g.f(-1, 1)))
    elif kind == 3:
        put(c.veh, PHYS + 0x18, g.f(-40, 40), g.angle(), g.f(-40, 40))
        put(c.veh, 0x650, g.pick(0.0, g.f(0, 2)))                                  # joltTime
        put(c.veh, 0x654, g.f(0, 720))                                             # joltWave
        put(c.veh, 0x4f4, g.f(0, 1500))                                            # speed
        c.vdef(0x4b0, 4, int(g.chance(0.1)))                                       # isNitrous
        c.vdef(0x524, 4, int(not g.chance(0.1)))                                   # joltVehicle
        c.vdef(0x52c, 4, fb(g.f(0.2, 2)))                                          # joltMaxTime
        c.vdef(0x530, 4, fb(g.f(0.05, 1)))                                         # joltTime
        c.vdef(0x12c, 4, fb(g.f(0, 30)))                                           # maxBodyPitch
        c.vdef(0x130, 4, fb(g.f(0, 30)))                                           # maxBodyRoll
        direction = g.pick(g.vec(-1, 1), [0.0, 0.0, 0.0], [0.0, 0.0, g.f(-1, 1)])
        c.args[0:3] = [fb(v) for v in direction]
        c.args[3] = fb(g.f(0, 3))
        c.args[4] = fb(g.f(0, 1))
        c.args[5] = fb(g.f(0, 500))
    elif kind == 4:
        puti(c.veh, 0x76c, int(g.chance(0.05)))                                    # nitrousVehicle
        put(c.veh, 0x650, g.pick(0.0, g.f(0, 2), g.f(0, 0.05)))
        put(c.veh, 0x654, g.pick(0.0, g.f(0, 720), g.f(0, 40000)))
        put(c.veh, 0x648, g.f(-30, 30), g.f(-30, 30))                              # joltDir
        c.vdef(0x52c, 4, fb(g.f(0.2, 2)))
        c.vdef(0x534, 4, fb(g.pick(0.0, g.f(0.5, 6))))                             # joltWaves
        c.ent(0x6c, 2, g.rng.randrange(-0x8000, 0x8000))
        c.ent(0x58, 4, fb(g.f(-30, 30)))
    return c


def main():
    out = sys.argv[1]
    per_kind = int(sys.argv[2]) if len(sys.argv) > 2 else 300
    rng = random.Random(int(sys.argv[3]) if len(sys.argv) > 3 else 1)
    g = Gen(rng)
    img = T6mpImage()
    for i in range(728):
        img.write(SCR_CONST + 2 * i, struct.pack('<H', i))
    notifies = []
    hooked = {'barrel': [0.0] * 3, 'matrix': [0.0] * 12}
    stubs = img.alloc(16)
    img.write(stubs, b'\xd9\xe8\xc3')                                              # fld1; ret

    def hook(uc, address, size, unused):
        sp = uc.reg_read(UC_X86_REG_ESP)
        if address == SCR_NOTIFY:
            notifies.append((img.r32(sp + 8) & 0xffff) << 8 | (img.r32(sp + 12) & 0xff))
        elif address == BONE_POS:
            img.wf(img.r32(sp + 12), *hooked['barrel'])
        elif address == BONE_MATRIX:
            img.wf(img.r32(sp + 12), *hooked['matrix'])
        elif address == LOCATIONAL_TRACE:
            trace = img.r32(sp + 4)
            img.write(trace, bytes(0x40))
            img.wf(trace + 0x10, 1.0)
        elif address == FX_VISIBILITY:
            uc.reg_write(UC_X86_REG_EIP, stubs)
            return
        uc.reg_write(UC_X86_REG_EIP, img.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)

    for address in (SCR_NOTIFY, SCR_ADDINT, BONE_POS, BONE_MATRIX, FX_VISIBILITY, LOCATIONAL_TRACE):
        img.uc.hook_add(UC_HOOK_CODE, hook, begin=address, end=address)

    veh = img.alloc(0x2260)
    vdef = img.alloc(0xa2c)
    ent = img.alloc(ENT_SIZE)
    scratch = img.alloc(0x100)
    clients = {index: img.alloc(0x6000) for index in (PLAYER_ENT, CLIENT_TARGET_ENT)}
    variant = img.alloc(0x400)
    weapdef = img.alloc(0x1000)
    dvar = img.alloc(0x60)
    img.w32(variant + 8, weapdef)
    img.w32(BG_WEAPON_VARIANTS, variant)
    img.w32(BG_WEAPON_VARIANTS + 4, variant)
    img.w32(dvar + 0x10, 1)
    img.w32(DVAR_LOCK_TURRET, dvar)
    img.w32(BG_VEHICLE_DEFS, vdef)
    blob = bytearray(b'VAO1' + struct.pack('<I', 0))
    count = 0
    for kind in range(7):
        for _ in range(per_kind):
            c = make(g, kind)
            # ---- stage ----
            img.write(veh, bytes(0x2260))
            img.write(veh, bytes(c.veh))
            img.write(vdef, bytes(0xa2c))
            img.write(ent, bytes(ENT_SIZE))
            img.w32(ent, 57)
            img.w32(ent + 0x168, veh)
            for index in (PLAYER_ENT, CLIENT_TARGET_ENT, TARGET_ENT):
                img.write(G_ENTITIES + index * ENT_SIZE, bytes(ENT_SIZE))
                img.w32(G_ENTITIES + index * ENT_SIZE, index)
            for client in clients.values():
                img.write(client, bytes(0x600))
            img.write(weapdef + 0x878, bytes(16))
            img.write(dvar + 0x18, b'\0')
            for region, index, where, value in c.writes:
                offset, size = where & 0xffffff, where >> 24
                data = struct.pack('<I', value)[:size]
                if region == 0:
                    img.write(ent + offset, data)
                elif region == 1:
                    if offset == 0x154:
                        data = struct.pack('<I', clients[index] if value else 0)
                    img.write(G_ENTITIES + index * ENT_SIZE + offset, data)
                elif region == 2:
                    img.write(clients[index] + offset, data)
                elif region == 3:
                    img.write(vdef + offset, data)
                elif region == 4:
                    img.write(weapdef + 0x878 + offset * 4, data)
                elif region == 5:
                    img.write(dvar + 0x18, data)
            hooked['barrel'] = c.barrel
            hooked['matrix'] = c.matrix
            del notifies[:]
            results = [0] * 4

            if kind == 0:
                img.call(0x4def60, [c.args[0]])
                results[0] = fb(img.st0())
            elif kind == 1:
                img.uc.reg_write(UC_X86_REG_XMM0, c.args[0])
                img.call(0xa742b4, [])
                results[0] = img.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff
            elif kind == 2:
                img.call(0x417df0, [vdef, veh + PHYS + 0x5c, veh + PHYS + 0x18, veh + PHYS + 0x74, ent, c.args[0]])
            elif kind == 3:
                img.write(scratch, struct.pack('<3I', *c.args[0:3]))
                img.call(0x674b20, [ent, scratch, c.args[3], c.args[4], c.args[5]])
            elif kind == 4:
                img.call(0x860270, [vdef], regs={'edi': ent})
            elif kind == 5:
                img.call(0x85ef00, [ent])
            elif kind == 6:
                img.call(0x85f950, [ent], regs={'esi': c.gunner})

            blob += struct.pack('<II', kind, c.gunner) + struct.pack('<%dI' % NARGS, *c.args)
            blob += struct.pack('<I', len(c.writes))
            for write in c.writes:
                blob += struct.pack('<4I', *write)
            blob += bytes(c.veh) + struct.pack('<15f', *(c.barrel + c.matrix))
            blob += img.read(veh, VEH) + img.read(ent + 0x54, 0x20) + struct.pack('<4I', *results)
            sent = notifies[:8]
            blob += struct.pack('<I', len(notifies)) + struct.pack('<8I', *(sent + [0] * (8 - len(sent))))
            count += 1
    struct.pack_into('<I', blob, 4, count)
    open(out, 'wb').write(blob)
    print('%d cases -> %s' % (count, out))


if __name__ == '__main__':
    main()
