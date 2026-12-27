"""Z-10c: retail t6zm routines behind the client's carrying movers and the CS_SLOWMOTION lerps, run alone in unicorn.

  * CG_UpdateMoverRecord 004eddf0 over a scratch centity (prevState pos / apos at +0x168 / +0x18c, nextState.lerp at
    +0x1e8 / +0x20c, clientLinkInfo.parentEnt +0x294, pose +0x2c / +0x38) and a scratch cg (snap / nextSnap): a sequence
    of snapshot pairs, the mover_info_t record (900 bytes) after each. cl_create_mover_info 00457680 is hooked (PMM_ALLOC
    is the game's allocator): it hands out a scratch record and makes it the map's root node; mover_info_t::init 006bed60,
    add_record 0043a210 and BG_EvaluateTrajectoryInternal 00639bb0 run unchanged.
  * BG_AdjustPositionForMover 00655d90 with handler 0 over that centity and record (cl_get_mover_info 00513670,
    get_position 004fd430, the full-matrix and the origin-only tails), with and without angles.
  * AdjustMovers 0042a670 with handler 0 (cg.movers = [the mover]), link 0: the pose it leaves on the centity. va 0052ba40
    is hooked (its TLS buffers are the game's).
  * Com_SetSlowMotion 00670fb0, the view time-scale lerp 004d3bf0, CG_ParseTimeScale 004b9750 (its sscanf 00a6dea2 is
    hooked: the four values are written as the CRT would convert them) and Com_Frame's Com_UpdateSlowMotion
    (0088b304..0088b395, run from its first to its last instruction with esi = msec) over g_slowmoCommon (025b9c08),
    com_codeTimeScale (02538a04) and com_frameTime (025ba4b8).
  * F-Z10C (`departed`, its own RNG): 00655d90 / 0042a670 over a centity that left the snapshot, with and without a
    record: prevState as the last CG_TransitionSnapshot copied it (and CG_ShutdownEntity's trType zeroing on half).
Never the game: scratch centity / cg / record buffers only. Output: Data/client_mover.json.
"""
import hashlib, json, math, os, random, struct
from pathlib import Path

os.environ.setdefault('T6MP_EXE', r'E:\GudStuff\t6zm.exe')
from t6mp_image import T6mpImage, T6MP, SENTINEL
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_ESI, UC_X86_REG_FPCW, \
    UC_X86_REG_FPSW, UC_X86_REG_FPTAG, UC_X86_REG_MXCSR, UC_X86_REG_EBP

f = lambda v: struct.unpack('<f', struct.pack('<f', v))[0]
bits = lambda v: struct.unpack('<I', struct.pack('<f', v))[0]
rng = random.Random(0x4eddf0)
t = T6mpImage()

CG_ARRAY, CG_ENTITIES, CL_MAP, DEDICATED = 0x111501c, 0x1116708, 0x3401658, 0x2538ac0
SLOWMO, CODE_TIMESCALE, FRAME_TIME = 0x25b9c08, 0x2538a04, 0x25ba4b8
t.w32(DEDICATED, 0)                                       # Dvar_GetInt(NULL) answers 0: not the dedicated build


def ret_from_hook(value=None):
    esp = t.uc.reg_read(UC_X86_REG_ESP)
    if value is not None:
        t.uc.reg_write(UC_X86_REG_EAX, value)
    t.uc.reg_write(UC_X86_REG_EIP, t.r32(esp))
    t.uc.reg_write(UC_X86_REG_ESP, esp + 4)


# cl_create_mover_info(cent): a scratch record, the map's root node {data, key, left, right}.
def create_mover_info(uc, address, size, _):
    esp = t.uc.reg_read(UC_X86_REG_ESP)
    cent = t.r32(esp + 4)
    record = t.alloc(0x384)
    node = t.alloc(0x14)
    t.w32(node, record); t.w32(node + 4, cent)
    t.w32(CL_MAP, node)
    ret_from_hook(record)
t.uc.hook_add(UC_HOOK_CODE, create_mover_info, begin=0x457680, end=0x457680)

va_buffer = t.alloc(0x400)
t.uc.hook_add(UC_HOOK_CODE, lambda uc, a, s, _: ret_from_hook(va_buffer), begin=0x52ba40, end=0x52ba40)

cg = t.alloc(0x85000)
t.w32(CG_ARRAY, cg)
snap = t.alloc(0x40); next_snap = t.alloc(0x40)
t.w32(cg + 0x24, snap); t.w32(cg + 0x28, next_snap)
MOVER = 37
cents = t.alloc(0x380 * (MOVER + 1))
t.w32(CG_ENTITIES, cents)
cent = cents + 0x380 * MOVER


def angle(): return f(rng.choice([0.0, 90.0, -90.0, 180.0, 270.0, rng.uniform(-360, 360), rng.uniform(-180, 180)]))
def vec(scale): return [f(rng.uniform(-scale, scale)) for _ in range(3)]


def trajectory(kind_choices, base, time):
    kind = rng.choice(kind_choices)
    return dict(type=kind, time=time - rng.randrange(0, 400), duration=rng.choice([0, 250, 1000, 5000]),
                base=base, delta=vec(400))


def write_trajectory(at, tr):
    t.write(at, bytes(0x24))
    t.write(at, bytes([tr['type']]))
    t.w32(at + 4, tr['time']); t.w32(at + 8, tr['duration'])
    t.wf(at + 0xc, *tr['base']); t.wf(at + 0x18, *tr['delta'])


def record_bits(record):
    return t.rbits(record, 0x384 // 4)


def tr_json(tr):
    return dict(type=tr['type'], time=tr['time'] & 0xffffffff, duration=tr['duration'], base=list(map(bits, tr['base'])),
                delta=list(map(bits, tr['delta'])))


# ---- CG_UpdateMoverRecord sequences, BG_AdjustPositionForMover / AdjustMovers on each step's record ----
POS_TYPES = [0, 1, 3, 4, 5, 0xa, 0xb, 0xc, 0xe]
sequences = []
origin_v = t.alloc(12); angles_v = t.alloc(12)
for sequence in range(24):
    t.w32(CL_MAP, 0)
    t.write(cent, bytes(0x380))
    t.write(cent + 4, bytes([0]))                          # pose.localClientNum
    time = 100000 + rng.randrange(0, 50000)
    linked = sequence % 8 == 7
    steps = []
    for step in range(rng.choice([1, 3, 6, 40])):
        snap_time = time
        time += rng.choice([50, 50, 50, 0, 100])
        next_time = time
        t.w32(snap + 8, snap_time); t.w32(next_snap + 8, next_time)
        prev_pos = trajectory(POS_TYPES, vec(3000), snap_time)
        prev_apos = trajectory(POS_TYPES, [angle(), angle(), angle()], snap_time)
        next_pos = trajectory(POS_TYPES, vec(3000), next_time)
        next_apos = trajectory(POS_TYPES, [angle(), angle(), angle()], next_time)
        pose_origin, pose_angles = vec(3000), [angle(), angle(), angle()]
        write_trajectory(cent + 0x168, prev_pos); write_trajectory(cent + 0x18c, prev_apos)
        write_trajectory(cent + 0x1e8, next_pos); write_trajectory(cent + 0x20c, next_apos)
        t.write(cent + 0x294, struct.pack('<H', 5 if linked else 0))
        t.wf(cent + 0x2c, *pose_origin); t.wf(cent + 0x38, *pose_angles)
        t.call(0x4eddf0, [0, MOVER])
        record = t.r32(t.r32(CL_MAP))
        row = dict(snapTime=snap_time, nextTime=next_time, linked=linked, prevPos=tr_json(prev_pos), prevApos=tr_json(prev_apos),
                   nextPos=tr_json(next_pos), nextApos=tr_json(next_apos), poseOrigin=list(map(bits, pose_origin)),
                   poseAngles=list(map(bits, pose_angles)), record=record_bits(record), adjust=[], movers=[])
        # BG_AdjustPositionForMover(0, 0, MOVER, from, to, origin, angles / NULL) over this record and prevState.
        for k in range(4):
            lo = snap_time - 200 - rng.randrange(0, 4000) if k == 0 else snap_time - rng.randrange(-100, 300)
            hi = next_time + rng.randrange(-120, 200)
            with_angles = k % 2 == 1
            o = vec(3000); a = [angle(), angle(), angle()]
            t.wf(origin_v, *o); t.wf(angles_v, *a)
            t.call(0x655d90, [0, 0, MOVER, lo, hi, origin_v, angles_v if with_angles else 0])
            row['adjust'].append(dict(fromTime=lo & 0xffffffff, toTime=hi & 0xffffffff, angles=with_angles,
                origin=list(map(bits, o)), anglesIn=list(map(bits, a)), originOut=t.rbits(origin_v, 3),
                anglesOut=t.rbits(angles_v, 3)))
        # AdjustMovers(0, 0, time, 0) with cg.movers = [MOVER]: the pose it leaves (put the pose back afterwards).
        t.w32(cg + 0x84558, MOVER); t.w32(cg + 0x84658, 1)
        for when in (snap_time - 30, next_time, (snap_time + next_time) // 2 + 7):
            t.wf(cent + 0x2c, *pose_origin); t.wf(cent + 0x38, *pose_angles)
            t.call(0x42a670, [0, 0, when, 0])
            row['movers'].append(dict(time=when & 0xffffffff, origin=t.rbits(cent + 0x2c, 3), angles=t.rbits(cent + 0x38, 3)))
        t.wf(cent + 0x2c, *pose_origin); t.wf(cent + 0x38, *pose_angles)
        steps.append(row)
    sequences.append(dict(steps=steps))

# No record: BG_AdjustPositionForMover / AdjustMovers from prevState alone.
no_record = []
for index in range(40):
    t.w32(CL_MAP, 0)
    prev_pos = trajectory([0], vec(3000), 1000); prev_apos = trajectory([0], [angle(), angle(), angle()], 1000)
    write_trajectory(cent + 0x168, prev_pos); write_trajectory(cent + 0x18c, prev_apos)
    o = vec(3000); a = [angle(), angle(), angle()]
    with_angles = index % 2 == 0
    t.wf(origin_v, *o); t.wf(angles_v, *a)
    t.call(0x655d90, [0, 0, MOVER, 5, 900, origin_v, angles_v if with_angles else 0])
    t.call(0x42a670, [0, 0, 777, 0])
    no_record.append(dict(prevPos=tr_json(prev_pos), prevApos=tr_json(prev_apos), angles=with_angles, origin=list(map(bits, o)),
        anglesIn=list(map(bits, a)), originOut=t.rbits(origin_v, 3), anglesOut=t.rbits(angles_v, 3),
        moverOrigin=t.rbits(cent + 0x2c, 3), moverAngles=t.rbits(cent + 0x38, 3)))


# ---- slow motion ----
FIELDS = [('enable', 0, 'b'), ('type', 4, 'i'), ('delayMsec', 8, 'i'), ('startTimescale', 0xc, 'f'), ('endTimescale', 0x10, 'f'),
          ('startMsec', 0x14, 'i'), ('endMsec', 0x18, 'i'), ('viewTimescale', 0x1c, 'f'), ('viewEnable', 0x20, 'b'),
          ('viewType', 0x24, 'i'), ('viewStartTimescale', 0x28, 'f'), ('viewEndTimescale', 0x2c, 'f'),
          ('viewStartMsec', 0x30, 'i'), ('viewEndMsec', 0x34, 'i')]


def read_slowmo():
    state = {}
    for name, off, kind in FIELDS:
        state[name] = t.read(SLOWMO + off, 1)[0] if kind == 'b' else t.r32(SLOWMO + off)
    state['codeTimeScale'] = t.r32(CODE_TIMESCALE)
    state['frameTime'] = t.r32(FRAME_TIME)
    return state


def write_slowmo(state):
    for name, off, kind in FIELDS:
        if kind == 'b': t.write(SLOWMO + off, bytes([state[name]]))
        else: t.w32(SLOWMO + off, state[name])
    t.w32(CODE_TIMESCALE, state['codeTimeScale'])
    t.w32(FRAME_TIME, state['frameTime'])


def scale(): return f(rng.choice([1.0, 0.5, 0.25, 0.3, 2.0, 0.0, rng.uniform(0.05, 3.0)]))


def random_state():
    return dict(enable=rng.choice([0, 1]), type=0, delayMsec=rng.choice([0, 0, 0, 30, -5]),
                startTimescale=bits(scale()), endTimescale=bits(scale()), startMsec=rng.randrange(0, 200000),
                endMsec=rng.randrange(0, 200000), viewTimescale=bits(scale()), viewEnable=rng.choice([0, 1]), viewType=0,
                viewStartTimescale=bits(scale()), viewEndTimescale=bits(scale()), viewStartMsec=rng.randrange(0, 200000),
                viewEndMsec=rng.randrange(0, 200000), codeTimeScale=bits(scale()), frameTime=rng.randrange(0, 2000000))


slowmo = dict(set=[], update=[], view=[], parse=[], timeline=[])
for index in range(200):
    before = random_state()
    if index % 9 == 0: before['endMsec'] = before['startMsec']
    if index % 11 == 0: before['viewEndMsec'] = before['viewStartMsec']
    write_slowmo(before)
    start, end = scale(), scale()
    if index % 7 == 0: end = start
    delta = rng.choice([0, 1, 50, 150, 500, 1000, 2500])
    t.call(0x670fb0, [bits(start), bits(end), delta])
    slowmo['set'].append(dict(before=before, start=bits(start), end=bits(end), deltaMsec=delta, after=read_slowmo()))

    write_slowmo(before)
    msec = rng.choice([1, 16, 33, 50, 100])
    uc = t.uc
    uc.reg_write(UC_X86_REG_ESP, 0x20000000 - 0x200); uc.reg_write(UC_X86_REG_EBP, 0x20000000)
    uc.reg_write(UC_X86_REG_ESI, msec)
    uc.reg_write(UC_X86_REG_FPCW, 0x27f); uc.reg_write(UC_X86_REG_FPSW, 0); uc.reg_write(UC_X86_REG_FPTAG, 0xffff)
    uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)
    uc.emu_start(0x88b304, 0x88b395, count=1000)
    slowmo['update'].append(dict(before=before, msec=msec, after=read_slowmo()))

    write_slowmo(before)
    seconds = f(rng.choice([0.0, 0.0005, 0.016, 0.033, 0.05, rng.uniform(0, 0.2)]))
    t.call(0x4d3bf0, [bits(seconds)])
    slowmo['view'].append(dict(before=before, seconds=bits(seconds), result=bits(f(t.st0())), after=read_slowmo()))

# CG_ParseTimeScale with the CRT's conversions written by the hooked sscanf.
scanned = {}
def sscanf_hook(uc, address, size, _):
    esp = t.uc.reg_read(UC_X86_REG_ESP)
    p_start_time, p_ms, p_start, p_end = (t.r32(esp + 12 + 4 * i) for i in range(4))
    t.w32(p_start_time, scanned['startTime']); t.w32(p_ms, scanned['ms'])
    t.wf(p_start, scanned['start']); t.wf(p_end, scanned['end'])
    ret_from_hook(4)
t.uc.hook_add(UC_HOOK_CODE, sscanf_hook, begin=0xa6dea2, end=0xa6dea2)
for index in range(200):
    before = random_state()
    write_slowmo(before)
    cg_time = rng.randrange(10000, 200000)
    t.w32(cg + 0x4808c, cg_time)
    t.write(cg + 0x48080, b'\0')
    start, end = scale(), scale()
    if index % 10 == 0: end = start
    ms = rng.choice([0, 0, 1, 150, 500, 1000, 2000, -50])
    start_time = cg_time + rng.choice([-3000, -1500, -500, -1, 0, 1, 200, rng.randrange(-2500, 2500)])
    scanned.update(startTime=start_time & 0xffffffff, ms=ms & 0xffffffff, start=start, end=end)
    t.call(0x4b9750, [])
    slowmo['parse'].append(dict(before=before, cgTime=cg_time, startTime=start_time, ms=ms, start=bits(start), end=bits(end),
        modified=t.read(cg + 0x48080, 1)[0], after=read_slowmo()))

# A timeline: setslowmotion(1 -> 0.3 over 0.5 s) parsed at cg.time, then frames of Com_UpdateSlowMotion and the view lerp.
state = random_state(); state.update(enable=0, viewEnable=0, delayMsec=0, codeTimeScale=bits(1.0), viewTimescale=bits(1.0), frameTime=500000)
write_slowmo(state)
t.w32(cg + 0x4808c, 120000)
scanned.update(startTime=120000, ms=500, start=f(1.0), end=f(0.3))
t.call(0x4b9750, [])
frames = []
for frame in range(60):
    msec = 16 if frame % 3 else 17
    t.w32(FRAME_TIME, (t.r32(FRAME_TIME) + msec) & 0xffffffff)
    uc = t.uc
    uc.reg_write(UC_X86_REG_ESP, 0x20000000 - 0x200); uc.reg_write(UC_X86_REG_EBP, 0x20000000)
    uc.reg_write(UC_X86_REG_ESI, msec); uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)
    uc.emu_start(0x88b304, 0x88b395, count=1000)
    t.call(0x4d3bf0, [bits(f(msec / 1000.0))])
    frames.append(dict(msec=msec, seconds=bits(f(msec / 1000.0)), result=bits(f(t.st0())), after=read_slowmo()))
slowmo['timeline'] = dict(start=state, cgTime=120000, configstring='120000 500 1 0.3', frames=frames)

# ---- F-Z10C: a centity that left the snapshot (its own RNG: the rows above stay as they were) ----
# While it was a packet entity: snapshot pairs whose CG_UpdateMoverRecord built a record (a carrying mover) or none (any
# other entity Pmove stood on). The departure as retail leaves the slot: the last CG_TransitionSnapshot copied nextState.lerp
# into prevState (0x1f dwords, cent +0x1e0 -> +0x160; dedicated map 0049a210), CG_ShutdownEntity (004989a0) zeroes
# prevState.pos / apos.trType for a ragdoll / physics trajectory (every other row here), and no record is added any more.
# Then BG_AdjustPositionForMover 00655d90 and AdjustMovers 0042a670 (handler 0) read the kept prevState and record.
krng = random.Random(0x655e72)
def kvec(scale): return [f(krng.uniform(-scale, scale)) for _ in range(3)]
def kangle(): return f(krng.choice([0.0, 90.0, -90.0, 180.0, krng.uniform(-360, 360)]))
def ktrajectory(base, time):
    return dict(type=krng.choice(POS_TYPES), time=time - krng.randrange(0, 400), duration=krng.choice([0, 250, 1000, 5000]),
                base=base, delta=kvec(400))
departed = []
for index in range(32):
    t.w32(CL_MAP, 0)
    t.write(cent, bytes(0x380))
    t.write(cent + 4, bytes([0]))
    time = 200000 + krng.randrange(0, 50000)
    recorded = index % 4 != 3
    steps = []
    for step in range(krng.choice([1, 2, 5, 12])):
        snap_time = time
        time += krng.choice([50, 50, 100])
        next_time = time
        t.w32(snap + 8, snap_time); t.w32(next_snap + 8, next_time)
        prev_pos = ktrajectory(kvec(3000), snap_time); prev_apos = ktrajectory([kangle(), kangle(), kangle()], snap_time)
        next_pos = ktrajectory(kvec(3000), next_time); next_apos = ktrajectory([kangle(), kangle(), kangle()], next_time)
        write_trajectory(cent + 0x168, prev_pos); write_trajectory(cent + 0x18c, prev_apos)
        write_trajectory(cent + 0x1e8, next_pos); write_trajectory(cent + 0x20c, next_apos)
        if recorded:
            t.call(0x4eddf0, [0, MOVER])
        steps.append(dict(snapTime=snap_time, nextTime=next_time, prevPos=tr_json(prev_pos), prevApos=tr_json(prev_apos),
                          nextPos=tr_json(next_pos), nextApos=tr_json(next_apos)))
    t.write(cent + 0x160, t.read(cent + 0x1e0, 0x7c))     # CG_TransitionSnapshot: prevState = nextState.lerp
    shutdown = index % 2 == 1
    if shutdown:                                          # CG_ShutdownEntity: prevState.pos / apos.trType = 0
        t.write(cent + 0x168, bytes(1)); t.write(cent + 0x18c, bytes(1))
    last = steps[-1]['nextTime']
    row = dict(recorded=recorded, shutdown=shutdown, steps=steps, adjust=[], movers=[])
    for k in range(6):
        lo = last - krng.randrange(-50, 400)
        hi = last + krng.randrange(0, 3000)
        with_angles = k % 2 == 1
        o = kvec(3000); a = [kangle(), kangle(), kangle()]
        t.wf(origin_v, *o); t.wf(angles_v, *a)
        t.call(0x655d90, [0, 0, MOVER, lo, hi, origin_v, angles_v if with_angles else 0])
        row['adjust'].append(dict(fromTime=lo & 0xffffffff, toTime=hi & 0xffffffff, angles=with_angles,
            origin=list(map(bits, o)), anglesIn=list(map(bits, a)), originOut=t.rbits(origin_v, 3), anglesOut=t.rbits(angles_v, 3)))
    t.w32(cg + 0x84558, MOVER); t.w32(cg + 0x84658, 1)
    for when in (last, last + 50, last + krng.randrange(100, 4000)):
        t.call(0x42a670, [0, 0, when, 0])
        row['movers'].append(dict(time=when & 0xffffffff, origin=t.rbits(cent + 0x2c, 3), angles=t.rbits(cent + 0x38, 3)))
    departed.append(row)

path = Path(__file__).parent / 'Data/client_mover.json'
path.write_text(json.dumps(dict(imageSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(), image=T6MP,
    entries=dict(updateMoverRecord='004eddf0', adjustPositionForMover='00655d90', adjustMovers='0042a670',
                 setSlowMotion='00670fb0', viewLerp='004d3bf0', parseTimeScale='004b9750', updateSlowMotion='0088b304..0088b395'),
    hooks=['00457680 cl_create_mover_info: a scratch record made the map root', '0052ba40 va: a scratch buffer',
           '00a6dea2 sscanf: the four values written as converted'],
    sequences=sequences, noRecord=no_record, departed=departed, slowMotion=slowmo), separators=(',', ':')))
print(f'{len(sequences)} mover sequences ({sum(len(s["steps"]) for s in sequences)} steps), {len(no_record)} without a record, '
      f'slow motion {len(slowmo["set"])} set / {len(slowmo["update"])} update / {len(slowmo["view"])} view / {len(slowmo["parse"])} parse, '
      f'{len(frames)} timeline frames, {len(departed)} departed centities -> {path}')
