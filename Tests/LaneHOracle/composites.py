"""Composite pmove routines run as structs on the two retail images (dedicated server and t6mp client), one function per
routine: the same case on both images, the results read back from the struct. Each composite has a generator of cases, a
server call and a t6mp call; h_oracle.py / t6mp_oracle.py record the vectors, image_authority.py measures the divergence.

Struct offsets are the retail ones (playerState_s: pm_type +4, pm_flags +0xc, pm_time +0x1c, velocity +0x34, jumpOriginZ +0xc4,
waterlevel +0x5b8; pml_t: frametime +0x24, walking +0x2c, groundTrace.cflags +0x54).
"""
import random
import struct

from h_oracle import fb, f32, db

PS_SIZE = 0x2a08
PM_TYPE, PM_FLAGS, VELOCITY, WATERLEVEL = 0x4, 0xc, 0x34, 0x5b8
PML_FRAMETIME, PML_WALKING, PML_CFLAGS = 0x24, 0x2c, 0x54

SERVER_FRICTION, T6MP_FRICTION = 0x00847d70, 0x00940be0
SERVER_DV_STOPSPEED, SERVER_DV_SLIDING = 0x023e8158, 0x023ea528
T6MP_DV_STOPSPEED, T6MP_DV_SLIDING = 0x0324d630, 0x0324fa00


def friction_case(rng):
    """Velocity, state and dvars of one PM_Friction call. The jumped / melee / dive flag paths call other routines and are
    excluded; slick (ground trace contents bit 2), the 0x80 flag, the 0x40000100 gate, water levels 0..6, spectators are in."""
    speed = rng.choice([0.5, 1.0, 3.0, f32(rng.uniform(0, 600)), f32(rng.uniform(0, 600)), f32(rng.uniform(0, 30))])
    ang = rng.uniform(0, 6.2831853)
    import math
    vx, vy = f32(speed * math.cos(ang)), f32(speed * math.sin(ang))
    vz = rng.choice([0.0, f32(rng.uniform(-300, 300))])
    return {
        'vel': [vx, vy, vz],
        'flags': rng.choice([0, 0, 0, 0x80, 0x40000000, 0x100]),
        'water': rng.choice([0, 0, 0, 1, 2, 3, 4, 5, 6]),
        'pmtype': rng.choice([0, 0, 0, 5]),
        'walking': rng.choice([0, 1, 1, 1]),
        'cflags': rng.choice([0, 0, 0, 2]),
        'frametime': rng.choice([f32(0.016), f32(0.015), f32(0.0078125), f32(rng.uniform(0.001, 0.066))]),
        'stop': rng.choice([100.0, 100.0, 80.0, 150.0]),
        'slide': rng.choice([0.0, 0.5, 1.0, 2.0, 0.25]),
    }


def friction_row(c):
    return [fb(c['vel'][0]), fb(c['vel'][1]), fb(c['vel'][2]), c['flags'], c['water'], c['pmtype'], c['walking'], c['cflags'],
            fb(c['frametime']), fb(c['stop']), fb(c['slide'])]


def _fake_dvar(img, glob, value):
    d = img.alloc(0x40)
    img.w32(d + 0x10, 2)
    img.wf(d + 0x18, value)
    img.w32(glob, d)


def _fill(img, ps, pml, c):
    img.write(ps, b'\0' * 0x600)
    img.write(pml, b'\0' * 0x100)
    img.wf(ps + VELOCITY, *c['vel'])
    img.w32(ps + PM_FLAGS, c['flags'])
    img.w32(ps + WATERLEVEL, c['water'])
    img.w32(ps + PM_TYPE, c['pmtype'])
    img.w32(pml + PML_WALKING, c['walking'])
    img.w32(pml + PML_CFLAGS, c['cflags'])
    img.wf(pml + PML_FRAMETIME, c['frametime'])


def friction_server(img, c):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _fill(img, ps, pml, c)
    img.w32(pm, ps)
    _fake_dvar(img, SERVER_DV_STOPSPEED, c['stop'])
    _fake_dvar(img, SERVER_DV_SLIDING, c['slide'])
    img.call(SERVER_FRICTION, args=[pml], regs={'eax': pm, 'edi': ps})
    return img.rfbits(ps + VELOCITY, 3)


def friction_t6mp(img, c):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _fill(img, ps, pml, c)
    img.w32(pm, ps)
    img.w32(T6MP_DV_STOPSPEED, img.fake_dvar(2, c['stop']))
    img.w32(T6MP_DV_SLIDING, img.fake_dvar(2, c['slide']))
    # esi = ps, edi = pml, stack = pm (0x00940be0)
    img.call(T6MP_FRICTION, [pm], regs={'esi': ps, 'edi': pml})
    return img.rbits(ps + VELOCITY, 3)


# ---- PM_SetMovementDir (server 0x00848c00, t6mp 0x009413e0) -----------------------------------------------------------
SERVER_SETDIR, T6MP_SETDIR = 0x00848c00, 0x009413e0
PS_ORIGIN, PS_EFLAGS, PS_GROUND, PS_MOVEDIR, PS_VIEWYAW, PS_PRONEDIR, PS_LADDERVEC = 0x28, 0xfc, 0xa4, 0xf8, 0x1fc, 0x464, 0xb4
PM_FORWARD, PM_RIGHT, PML_PREVORIGIN = 0x28, 0x29, 0x84


def setdir_case(rng):
    import math
    origin = [f32(rng.uniform(-2000, 2000)) for _ in range(3)]
    step = rng.choice([0.0, 0.05, 1.0, 3.0, 20.0, f32(rng.uniform(0, 40))])
    ang = rng.uniform(0, 6.2831853)
    prev = [f32(origin[0] - step * math.cos(ang)), f32(origin[1] - step * math.sin(ang)), f32(origin[2] - rng.choice([0.0, rng.uniform(-5, 5)]))]
    return {
        'origin': origin, 'prev': prev,
        'flags': rng.choice([0, 0, 0, 8, 1]),
        'yaw': f32(rng.uniform(-360, 720)), 'prone': f32(rng.uniform(-360, 720)),
        'ladder': [f32(rng.uniform(-1, 1)), f32(rng.uniform(-1, 1))],
        'ground': rng.choice([0x3ff, 0x3fe, 0x3fe]),
        'fwd': rng.choice([0, 127, -127, 64, -64, rng.randint(-127, 127)]), 'right': rng.choice([0, 127, -127, rng.randint(-127, 127)]),
        'frametime': f32(rng.choice([0.016, 0.0078125, 0.033])),
    }


def setdir_row(c):
    return [fb(x) for x in c['origin']] + [fb(x) for x in c['prev']] + [c['flags'], fb(c['yaw']), fb(c['prone']),
            fb(c['ladder'][0]), fb(c['ladder'][1]), c['ground'], c['fwd'], c['right'], fb(c['frametime'])]


def _setdir_fill(img, ps, pml, pm, c):
    img.write(ps, b'\0' * 0x600)
    img.write(pml, b'\0' * 0x100)
    img.write(pm, b'\0' * 0x100)
    img.w32(pm, ps)
    img.wf(ps + PS_ORIGIN, *c['origin'])
    img.wf(pml + PML_PREVORIGIN, *c['prev'])
    img.w32(ps + PM_FLAGS, c['flags'])
    img.wf(ps + PS_VIEWYAW, c['yaw'])
    img.wf(ps + PS_PRONEDIR, c['prone'])
    img.wf(ps + PS_LADDERVEC, *c['ladder'])
    img.w32(ps + PS_GROUND, c['ground'])
    img.write(pm + PM_FORWARD, struct.pack('<bb', c['fwd'], c['right']))
    img.wf(pml + PML_FRAMETIME, c['frametime'])
    img.w32(ps + PS_MOVEDIR, 0xdeadbeef)


def setdir_server(img, c):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _setdir_fill(img, ps, pml, pm, c)
    img.call(SERVER_SETDIR, ecx=pml, regs={'eax': pm})
    return [img.r32(ps + PS_MOVEDIR)]


def setdir_t6mp(img, c):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _setdir_fill(img, ps, pml, pm, c)
    img.call(T6MP_SETDIR, regs={'edi': pm, 'ecx': pml})
    return [img.r32(ps + PS_MOVEDIR)]


# ---- PM_DoSlideAdjustments (server 0x00848210, t6mp 0x00940ff0), PM_Accelerate inside ---------------------------------------
SERVER_DOSLIDE, T6MP_DOSLIDE = 0x00848210, 0x00940ff0
PML_NORMAL, PML_HITTYPE = 0x40, 0x5c
DS_SERVER = {'wish': 0x023e8128, 'cap': 0x023ea41c, 'inv': 0x023e8110, 'accel': 0x023e817c, 'swish': 0x023ea450, 'stop': 0x023e8158}
DS_T6MP = {'wish': 0x0324d600, 'cap': 0x0324f8f0, 'inv': 0x0324d5e8, 'accel': 0x0324d654, 'swish': 0x0324f924, 'stop': 0x0324d630}


def doslide_case(rng):
    import math
    ang = rng.uniform(0, 6.2831853)
    nz = rng.choice([0.0, 0.1, 0.5, 0.9, f32(rng.uniform(0, 1))])
    r = math.sqrt(max(0.0, 1 - nz * nz))
    speed = rng.choice([0.0, 50.0, 200.0, 350.0, 500.0, f32(rng.uniform(0, 900))])
    va = rng.uniform(0, 6.2831853)
    return {
        'normal': [f32(r * math.cos(ang)), f32(r * math.sin(ang)), f32(nz)],
        'vel': [f32(speed * math.cos(va)), f32(speed * math.sin(va)), rng.choice([0.0, f32(rng.uniform(-200, 200))])],
        'flags': rng.choice([0, 0x40000000, 0x40000000, 0x40000000 | 8, 8]),
        'cflags': rng.choice([0, 2, 2, 0]),
        'hit': rng.choice([0, 1, 1]),
        'frametime': f32(rng.choice([0.016, 0.0078125, 0.033])),
        'wish': rng.choice([80.0, 100.0, 150.0, f32(rng.uniform(10, 300))]),
        'cap': rng.choice([100.0, 200.0, 320.0, f32(rng.uniform(50, 500))]),
        'inv': rng.choice([100.0, 200.0, 333.0, f32(rng.uniform(50, 500))]),
        'accel': rng.choice([2.0, 4.0, 10.0, f32(rng.uniform(1, 20))]),
        'swish': rng.choice([30.0, 100.0, f32(rng.uniform(10, 200))]),
        'stop': rng.choice([100.0, 80.0, 150.0]),
    }


def doslide_row(c):
    return [fb(x) for x in c['normal']] + [fb(x) for x in c['vel']] + [c['flags'], c['cflags'], c['hit'], fb(c['frametime']),
            fb(c['wish']), fb(c['cap']), fb(c['inv']), fb(c['accel']), fb(c['swish']), fb(c['stop'])]


def _doslide_fill(img, ps, pml, c, globs, fake):
    img.write(ps, b'\0' * 0x600)
    img.write(pml, b'\0' * 0x100)
    img.wf(ps + VELOCITY, *c['vel'])
    img.w32(ps + PM_FLAGS, c['flags'])
    img.wf(pml + PML_NORMAL, *c['normal'])
    img.w32(pml + PML_CFLAGS, c['cflags'])
    img.w32(pml + PML_HITTYPE, c['hit'])
    img.wf(pml + PML_FRAMETIME, c['frametime'])
    for k in ('wish', 'cap', 'inv', 'accel', 'swish', 'stop'):
        fake(img, globs[k], c[k])


def doslide_server(img, c):
    img.reset_heap()
    ps, pml = img.alloc(PS_SIZE), img.alloc(0x100)
    _doslide_fill(img, ps, pml, c, DS_SERVER, _fake_dvar)
    img.call(SERVER_DOSLIDE, args=[ps], regs={'eax': pml})
    return img.rfbits(ps + VELOCITY, 3)


def doslide_t6mp(img, c):
    img.reset_heap()
    ps, pml = img.alloc(PS_SIZE), img.alloc(0x100)
    _doslide_fill(img, ps, pml, c, DS_T6MP, lambda i, g, v: i.w32(g, i.fake_dvar(2, v)))
    img.call(T6MP_DOSLIDE, [], regs={"eax": pml, "ecx": ps})
    return img.rbits(ps + VELOCITY, 3)


# ---- Mantle_CapView (server 0x0083ad90, t6mp 0x00605c00) ---------------------------------------------------------------------
SERVER_CAPVIEW, T6MP_CAPVIEW = 0x0083ad90, 0x00605c00
CV_SERVER = {'enable': 0x023e80d0, 'cap': 0x023e8100}
CV_T6MP = {'enable': 0x0324d5a0, 'cap': 0x0324d5d0}
PS_MANTLEYAW, PS_DELTAYAW = 0x510, 0x9c


def capview_case(rng):
    return {'view': f32(rng.uniform(-360, 720)), 'mantle': f32(rng.uniform(-360, 720)), 'delta': f32(rng.uniform(-500, 500)),
            'cap': rng.choice([60.0, 30.0, 90.0, f32(rng.uniform(5, 120))]), 'enable': rng.choice([1, 1, 1, 0])}


def capview_row(c):
    return [fb(c['view']), fb(c['mantle']), fb(c['delta']), fb(c['cap']), c['enable']]


def _capview_fill(img, ps, c, g, boolfake, floatfake):
    img.write(ps, b'\0' * 0x600)
    img.wf(ps + 0x1fc, c['view'])
    img.wf(ps + PS_MANTLEYAW, c['mantle'])
    img.wf(ps + PS_DELTAYAW, c['delta'])
    boolfake(img, g['enable'], c['enable'])
    floatfake(img, g['cap'], c['cap'])


def _bool_server(img, glob, v):
    d = img.alloc(0x40)
    img.w32(d + 0x10, 1)
    img.write(d + 0x18, bytes([v]))
    img.w32(glob, d)


def capview_server(img, c):
    img.reset_heap()
    ps = img.alloc(PS_SIZE)
    _capview_fill(img, ps, c, CV_SERVER, _bool_server, _fake_dvar)
    img.call(SERVER_CAPVIEW, regs={'esi': ps})
    return [img.rfbits(ps + PS_DELTAYAW, 1)[0], img.rfbits(ps + 0x1fc, 1)[0]]


def capview_t6mp(img, c):
    img.reset_heap()
    ps = img.alloc(PS_SIZE)
    _capview_fill(img, ps, c, CV_T6MP, _bool_server, lambda i, g, v: i.w32(g, i.fake_dvar(2, v)))
    img.call(T6MP_CAPVIEW, [ps])
    return [img.rbits(ps + PS_DELTAYAW, 1)[0], img.rbits(ps + 0x1fc, 1)[0]]


# ---- PM_FlyMove (server 0x00848e60, t6mp 0x00944420); PM_StepSlideMove is replaced by a return --------------------------------
SERVER_FLYMOVE, T6MP_FLYMOVE = 0x00848e60, 0x00944420
SERVER_STEPSLIDE, T6MP_STEPSLIDE = 0x008561d0, 0x005d9630
FM_SERVER = {'stop': 0x023e8158, 'slide': 0x023ea528, 'spect': 0x023ea384}
FM_T6MP = {'stop': 0x0324d630, 'slide': 0x0324fa00, 'spect': 0x0324f858}
PS_SPEED, PS_LEANF = 0x94, 0x90
PML_RIGHT = 0x0c
PM_BUTTONS0 = 0x08
PM_LASTINPUT_SERVER, PM_LASTINPUT_T6MP = 0x46, 0x3e


def flymove_case(rng):
    import math
    ang = rng.uniform(0, 6.2831853)
    pit = rng.uniform(-1.4, 1.4)
    right = [f32(math.cos(ang + 1.5707963) * math.cos(pit) * 0 + math.cos(ang - 1.5707963)), f32(math.sin(ang - 1.5707963)), f32(rng.choice([0.0, 0.0, rng.uniform(-0.3, 0.3)]))]
    speed = rng.choice([190, 190, 250, 400, rng.randint(1, 600), 0])
    return {
        'right': right, 'speed': speed, 'leanf': rng.choice([0.0, 0.0, 0.5, -1.0]),
        'flags': rng.choice([0, 0, 0x40]), 'pmtype': rng.choice([5, 5, 0]),
        'vel': [f32(rng.uniform(-400, 400)) for _ in range(3)],
        'fwd': rng.choice([0, 127, -127, 64, rng.randint(-127, 127)]), 'rgt': rng.choice([0, 127, -127, rng.randint(-127, 127)]),
        'buttons': rng.choice([0, 0, 0x80000000, 0x00100000, 0x80100000, 0x02000000, 0x01000000, 0x03000000]),
        'lastinput': rng.choice([0, 0, 3]),
        'frametime': f32(rng.choice([0.016, 0.0078125, 0.033])),
        'water': rng.choice([0, 0, 0, 3]), 'walking': rng.choice([0, 0, 1]), 'cflags': rng.choice([0, 0, 2]),
        'stop': rng.choice([100.0, 80.0]), 'slide': rng.choice([0.5, 1.5]), 'spect': rng.choice([2.0, 1.0, 3.5]),
    }


def flymove_row(c):
    return [fb(x) for x in c['right']] + [c['speed'], fb(c['leanf']), c['flags'], c['pmtype']] + [fb(x) for x in c['vel']] + [
        c['fwd'], c['rgt'], c['buttons'], c['lastinput'], fb(c['frametime']), c['water'], c['walking'], c['cflags'],
        fb(c['stop']), fb(c['slide']), fb(c['spect'])]


def _flymove_fill(img, ps, pml, pm, c, lastinput_off):
    img.write(ps, b'\0' * 0x600)
    img.write(pml, b'\0' * 0x100)
    img.write(pm, b'\0' * 0x100)
    img.w32(pm, ps)
    img.w32(ps + PS_SPEED, c['speed'])
    img.wf(ps + PS_LEANF, c['leanf'])
    img.w32(ps + PM_FLAGS, c['flags'])
    img.w32(ps + PM_TYPE, c['pmtype'])
    img.wf(ps + VELOCITY, *c['vel'])
    img.w32(ps + WATERLEVEL, c['water'])
    img.write(pm + PM_FORWARD, struct.pack('<bb', c['fwd'], c['rgt']))
    img.w32(pm + PM_BUTTONS0, c['buttons'])
    img.write(pm + lastinput_off, struct.pack('<H', c['lastinput']))
    img.wf(pml + PML_RIGHT, *c['right'])
    img.wf(pml + PML_FRAMETIME, c['frametime'])
    img.w32(pml + PML_WALKING, c['walking'])
    img.w32(pml + PML_CFLAGS, c['cflags'])


_installed = set()


def _once(img, address, kind):
    """True the first time a hook of this kind is requested for the address on this image (two hooks at one address would both pop the stack)."""
    key = (id(img), address)
    if key in _installed:
        return False
    _installed.add(key)
    return True


def _skip_function(img, address):
    if not _once(img, address, 'skip'):
        return
    from unicorn import UC_HOOK_CODE
    from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP
    import struct as st

    def hook(uc, addr, size, ud):
        if addr == address:
            esp = uc.reg_read(UC_X86_REG_ESP)
            ret = st.unpack('<I', bytes(uc.mem_read(esp, 4)))[0]
            uc.reg_write(UC_X86_REG_ESP, esp + 4)
            uc.reg_write(UC_X86_REG_EIP, ret)
    img.uc.hook_add(UC_HOOK_CODE, hook, begin=address, end=address)


_hooked = set()


def flymove_server(img, c):
    if id(img) not in _hooked:
        _skip_function(img, SERVER_STEPSLIDE)
        _hooked.add(id(img))
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _flymove_fill(img, ps, pml, pm, c, PM_LASTINPUT_SERVER)
    _fake_dvar(img, FM_SERVER['stop'], c['stop'])
    _fake_dvar(img, FM_SERVER['slide'], c['slide'])
    _fake_dvar(img, FM_SERVER['spect'], c['spect'])
    img.call(SERVER_FLYMOVE, args=[pm, pml])
    return img.rfbits(ps + VELOCITY, 3)


def flymove_t6mp(img, c):
    if id(img) not in _hooked:
        _skip_function(img, T6MP_STEPSLIDE)
        _hooked.add(id(img))
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _flymove_fill(img, ps, pml, pm, c, PM_LASTINPUT_T6MP)
    for k in ('stop', 'slide', 'spect'):
        img.w32(FM_T6MP[k], img.fake_dvar(2, c[k]))
    img.call(T6MP_FLYMOVE, [pm, pml])
    return img.rbits(ps + VELOCITY, 3)


# ---- PM_DamageScale_Walk (server 0x00848b30, esi = damage timer, xmm0; t6mp 0x004b09d0, stack timer, st0) ---------------------
SERVER_DMGSCALE, T6MP_DMGSCALE = 0x00848b30, 0x004b09d0
DM_SERVER = {'max': 0x023ea424, 'min': 0x023ea328}
DM_T6MP = {'max': 0x0324f8f8, 'min': 0x0324f7fc}


def dmgscale_case(rng):
    return {
        'timer': rng.choice([0, 0, 1, 100, 250, rng.randint(-50, 1500)]),
        'max': rng.choice([0.0, 500.0, 1000.0, f32(rng.uniform(1, 3000))]),
        'min': rng.choice([0.25, 0.5, 1.0, f32(rng.uniform(0, 2))]),
    }


def dmgscale_row(c):
    return [c['timer'], fb(c['max']), fb(c['min'])]


def dmgscale_server(img, c):
    img.reset_heap()
    _fake_dvar(img, DM_SERVER['max'], c['max'])
    _fake_dvar(img, DM_SERVER['min'], c['min'])
    img.call(SERVER_DMGSCALE, regs={'esi': c['timer']})
    return img.xmm(0) & 0xffffffff


def dmgscale_t6mp(img, c):
    img.reset_heap()
    img.w32(DM_T6MP['max'], img.fake_dvar(2, c['max']))
    img.w32(DM_T6MP['min'], img.fake_dvar(2, c['min']))
    img.call(T6MP_DMGSCALE, [c['timer']])
    return img.st0()


# ---- PM_UpdatePronePitch (server 0x0084f1e0: ecx = pm, edi = pml; t6mp 0x0047b9a0: stack pm, pml). BG_CheckProne (server
# 0x00842ec0, t6mp 0x005b9a60) is replaced by a return with al = 1: its trace world is the GJK harness' business. -------------------
SERVER_PRONEPITCH, T6MP_PRONEPITCH = 0x0084f1e0, 0x0047b9a0
SERVER_CHECKPRONE, T6MP_CHECKPRONE = 0x00842ec0, 0x005b9a60
PS_GROUND, PS_VHTARGET, PS_YAW, PS_PRONEDIR_, PS_PRONEPITCH, PS_TORSOPITCH_, PS_WAIST, PS_TORSO, PS_EVSEQ = 0xa4, 0x204, 0x1fc, 0x464, 0x468, 0x46c, 0x4d8, 0x4dc, 0x158
PML_GROUNDPLANE, PML_NORMAL, PML_WALKABLE = 0x30, 0x40, 0x6c


def _stub_return(img, address, eax):
    if not _once(img, address, 'stub'):
        return
    from unicorn import UC_HOOK_CODE
    from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX
    import struct as st

    def hook(uc, addr, size, ud):
        if addr == address:
            esp = uc.reg_read(UC_X86_REG_ESP)
            ret = st.unpack('<I', bytes(uc.mem_read(esp, 4)))[0]
            uc.reg_write(UC_X86_REG_ESP, esp + 4)
            uc.reg_write(UC_X86_REG_EAX, eax)
            uc.reg_write(UC_X86_REG_EIP, ret)
    img.uc.hook_add(UC_HOOK_CODE, hook, begin=address, end=address)


def pronepitch_case(rng):
    import math
    ground = rng.choice([0x3ff, 0x3fe, 0x3fe, 0x3fe])
    if rng.random() < 0.3:
        n = [0.0, 0.0, 1.0]
    else:
        a = rng.uniform(0, 6.2831853)
        s = rng.uniform(0.0, 0.7)
        n = [math.cos(a) * s, math.sin(a) * s, math.sqrt(1 - s * s)]
    # BG_CheckProne is the trace world's: the airborne cases keep vh 0x16 (the forced crouch event) so it is never reached.
    return {
        'ground': ground, 'vh': 0x16 if ground == 0x3ff else rng.choice([0x16, 0x0b, 0x28, 0x16]),
        'flags': rng.choice([1, 1, 1, 0, 0x1000 | 1]), 'pmtype': rng.choice([0, 0, 7, 5]),
        'plane': rng.choice([0, 1, 1, 1]), 'walkable': rng.choice([0, 1, 1]),
        'n': [f32(x) for x in n],
        'frametime': f32(rng.choice([0.016, 0.0078125, 0.033, 0.05])),
        'dir': f32(rng.uniform(-360, 720)), 'pitch': f32(rng.choice([0.0, rng.uniform(-80, 80), rng.uniform(-360, 360)])),
        'tpitch': f32(rng.choice([0.0, rng.uniform(-80, 80)])), 'yaw': f32(rng.uniform(-360, 720)),
        'waist': f32(rng.choice([0.0, 10.0, 55.0, -60.0])), 'torso': f32(rng.choice([0.0, -20.0, 51.0])),
        'water': rng.choice([0, 0, 2]),
    }


def pronepitch_row(c):
    return [c['ground'], c['vh'], c['flags'], c['pmtype'], c['plane'], c['walkable']] + [fb(x) for x in c['n']] + [
        fb(c['frametime']), fb(c['dir']), fb(c['pitch']), fb(c['tpitch']), fb(c['yaw']), fb(c['waist']), fb(c['torso']), c['water']]


def _pronepitch_fill(img, ps, pml, pm, c):
    img.write(ps, b'\0' * 0x600)
    img.write(pml, b'\0' * 0x100)
    img.write(pm, b'\0' * 0x100)
    img.w32(pm, ps)
    img.w32(ps + PM_TYPE, c['pmtype'])
    img.w32(ps + PM_FLAGS, c['flags'])
    img.w32(ps + PS_GROUND, c['ground'])
    img.w32(ps + PS_VHTARGET, c['vh'])
    img.w32(ps + WATERLEVEL, c['water'])
    img.wf(ps + PS_YAW, c['yaw'])
    img.wf(ps + PS_PRONEDIR_, c['dir'])
    img.wf(ps + PS_PRONEPITCH, c['pitch'])
    img.wf(ps + PS_TORSOPITCH_, c['tpitch'])
    img.wf(ps + PS_WAIST, c['waist'])
    img.wf(ps + PS_TORSO, c['torso'])
    img.w32(pml + PML_GROUNDPLANE, c['plane'])
    img.write(pml + PML_WALKABLE, bytes([c['walkable']]))
    img.wf(pml + PML_NORMAL, *c['n'])
    img.wf(pml + PML_FRAMETIME, c['frametime'])


def _pronepitch_out(img, ps):
    return [img.r32(ps + PS_PRONEPITCH), img.r32(ps + PS_TORSOPITCH_), img.r32(ps + PM_FLAGS), img.r32(ps + PS_EVSEQ) & 0xffff]


def pronepitch_server(img, c):
    if id(img) not in _hooked:
        _stub_return(img, SERVER_CHECKPRONE, 1)
        _hooked.add(id(img))
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _pronepitch_fill(img, ps, pml, pm, c)
    img.call(SERVER_PRONEPITCH, ecx=pm, regs={'edi': pml})
    return _pronepitch_out(img, ps)


def pronepitch_t6mp(img, c):
    if id(img) not in _hooked:
        _stub_return(img, T6MP_CHECKPRONE, 1)
        _hooked.add(id(img))
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _pronepitch_fill(img, ps, pml, pm, c)
    img.call(T6MP_PRONEPITCH, [pm, pml])
    return _pronepitch_out(img, ps)


# ---- BG_CalcBob, no-weapon branch (server 0x0084cda0: eax = pm, esi = pml, edx = old bob cycle, [esp+4] = bobmove; t6mp
# 0x009426e0: eax = pm, edi = pml, esi = old, [esp+4] = bobmove) ---------------------------------------------------------------
SERVER_CALCBOB, T6MP_CALCBOB = 0x0084cda0, 0x009426e0
PML_MSEC = 0x28


def calcbob_case(rng):
    return {'msec': rng.choice([4, 8, 16, 33, rng.randint(1, 100)]), 'old': rng.randint(0, 255),
            'bob': f32(rng.choice([0.0, 0.3, 1.2, rng.uniform(0, 10), rng.uniform(0, 30)])),
            'flags': rng.choice([0, 0, 0x1000]), 'water': rng.choice([0, 0, 3])}


def calcbob_row(c):
    return [c['msec'], c['old'], fb(c['bob']), c['flags'], c['water']]


def _calcbob_fill(img, ps, pml, pm, c):
    img.write(ps, b'\0' * 0x600)
    img.write(pml, b'\0' * 0x100)
    img.write(pm, b'\0' * 0x100)
    img.w32(pm, ps)
    img.w32(ps + PM_FLAGS, c['flags'])
    img.w32(ps + WATERLEVEL, c['water'])
    img.w32(pml + PML_MSEC, c['msec'])


def calcbob_server(img, c):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _calcbob_fill(img, ps, pml, pm, c)
    return img.call(SERVER_CALCBOB, args=[fb(c['bob'])], regs={'eax': pm, 'esi': pml, 'edx': c['old']}) & 0xffffffff


def calcbob_t6mp(img, c):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x100)
    _calcbob_fill(img, ps, pml, pm, c)
    return img.call(T6MP_CALCBOB, [fb(c['bob'])], regs={'eax': pm, 'edi': pml, 'esi': c['old']}) & 0xffffffff


# ---- PM_StepSlideMove's stair smoothing, run as a code range (server 0x00856a0f..0x00856a75, t6mp 0x005d9d9c..0x005d9e1a) ------------
# The range needs no callee but fabsf: the registers and stack slots the compiler left for it are set by hand
# (server: edi = ps, esi = pm, [esp+0x58] = start origin z, [esp+0x30] = step size; t6mp: edi = ps, ebx = &ps.velocity, esi = pm,
# [esp+0x44] = start origin z, [esp+0x10] = step size, xmm1 = the abs mask).
SERVER_SMOOTH, T6MP_SMOOTH = (0x00856a0f, 0x00856a75), (0x005d9d9c, 0x005d9e1a)


def smooth_case(rng):
    step = rng.choice([18.0, 18.0, 10.0])
    return {'oz': f32(rng.uniform(0, 200)), 'dz': f32(rng.choice([rng.uniform(0.5, step), rng.uniform(0.5, 3.0), rng.uniform(-step, -0.5)])),
            'step': step, 'vel': [f32(rng.uniform(-300, 300)) for _ in range(3)]}


def smooth_row(c):
    return [fb(c['oz']), fb(c['dz']), fb(c['step'])] + [fb(x) for x in c['vel']]


def _run_range(img, start, end, regs, writes, xmm=None):
    from unicorn.x86_const import (UC_X86_REG_ESP, UC_X86_REG_EBP, UC_X86_REG_EDI, UC_X86_REG_ESI, UC_X86_REG_EBX, UC_X86_REG_FPCW,
                                   UC_X86_REG_FPSW, UC_X86_REG_FPTAG, UC_X86_REG_MXCSR, UC_X86_REG_XMM0)
    uc = img.uc
    from retail_image import STACK as S  # same constant in both images
    esp = S - 0x1000
    for off, data in writes.items():
        uc.mem_write(esp + off, data)
    uc.reg_write(UC_X86_REG_ESP, esp)
    uc.reg_write(UC_X86_REG_EBP, S)
    names = {'edi': UC_X86_REG_EDI, 'esi': UC_X86_REG_ESI, 'ebx': UC_X86_REG_EBX, 'ebp': UC_X86_REG_EBP}
    for n, v in regs.items():
        uc.reg_write(names[n], v)
    uc.reg_write(UC_X86_REG_FPCW, 0x27f)
    uc.reg_write(UC_X86_REG_FPSW, 0)
    uc.reg_write(UC_X86_REG_FPTAG, 0xffff)
    uc.reg_write(UC_X86_REG_MXCSR, 0x1f80)
    for i, v in (xmm or {}).items():
        uc.reg_write(UC_X86_REG_XMM0 + i, v)
    uc.emu_start(start, end, count=100000)


def _smooth_fill(img, ps, pm, c):
    img.write(ps, b'\0' * 0x600)
    img.write(pm, b'\0' * 0x300)
    img.wf(ps + 0x30, f32(c['oz'] + c['dz']))
    img.wf(ps + 0x34, *c['vel'])


def smooth_server(img, c):
    img.reset_heap()
    ps, pm = img.alloc(PS_SIZE), img.alloc(0x300)
    _smooth_fill(img, ps, pm, c)
    sz = struct.pack('<f', c['oz']); st = struct.pack('<f', c['step'])
    _run_range(img, SERVER_SMOOTH[0], SERVER_SMOOTH[1], {'edi': ps, 'esi': pm}, {0x58: sz, 0x30: st})
    return img.rfbits(ps + 0x34, 3) + img.rfbits(pm + 0x1b0, 1)


def smooth_t6mp(img, c):
    img.reset_heap()
    ps, pm = img.alloc(PS_SIZE), img.alloc(0x300)
    _smooth_fill(img, ps, pm, c)
    sz = struct.pack('<f', c['oz']); st = struct.pack('<f', c['step'])
    mask = int.from_bytes(struct.pack('<4I', *([0x7fffffff] * 4)), 'little')
    _run_range(img, T6MP_SMOOTH[0], T6MP_SMOOTH[1], {'edi': ps, 'ebx': ps + 0x34, 'esi': pm}, {0x44: sz, 0x10: st}, {1: mask})
    return img.rbits(ps + 0x34, 3) + img.rbits(pm + 0x1a0, 1)


# ---- PM_AirMove's ground-plane clip, as a code range (server 0x0084945b..0x008494f6: ebp = ps, ebx = pml; t6mp 0x00947314..0x0094738b:
# ebp = ps, ebx = pml) ---------------------------------------------------------------------------------------------------------------
SERVER_AIRCLIP, T6MP_AIRCLIP = (0x00849465, 0x008494f6), (0x00947314, 0x0094738b)


def airclip_case(rng):
    import math
    a = rng.uniform(0, 6.2831853)
    s = rng.choice([0.0, rng.uniform(0, 0.8)])
    n = [f32(math.cos(a) * s), f32(math.sin(a) * s), f32(math.sqrt(max(0.0, 1 - s * s)))]
    return {'n': n, 'vel': [f32(rng.choice([rng.uniform(-400, 400), rng.uniform(-4, 4), 0.0])) for _ in range(3)]}


def airclip_row(c):
    return [fb(x) for x in c['n']] + [fb(x) for x in c['vel']]


def _airclip_run(img, rng_, ps_, pml_):
    pass


def airclip_server(img, c):
    img.reset_heap()
    ps, pml = img.alloc(PS_SIZE), img.alloc(0x100)
    img.wf(ps + 0x34, *c['vel']); img.wf(pml + 0x40, *c['n'])
    _run_range(img, SERVER_AIRCLIP[0], SERVER_AIRCLIP[1], {'ebp': ps, 'ebx': pml}, {})
    return img.rfbits(ps + 0x34, 3)


def airclip_t6mp(img, c):
    img.reset_heap()
    ps, pml = img.alloc(PS_SIZE), img.alloc(0x100)
    img.wf(ps + 0x34, *c['vel']); img.wf(pml + 0x40, *c['n'])
    _run_range(img, T6MP_AIRCLIP[0], T6MP_AIRCLIP[1], {'ebp': ps, 'ebx': pml}, {})
    return img.rbits(ps + 0x34, 3)


# ---- PM_CrashLand's damage from the fall delta, as a code range (server 0x0084a012..0x0084a071: xmm0 = delta, xmm1 = 128.0, result [esp+0x10];
# t6mp 0x00941886..0x0094190a: xmm0 = delta, result [esp+0x1c]) -------------------------------------------------------------------------
def crashdmg_case(rng):
    k = rng.randint(0, 100)
    edge = f32(128.0 + k * 1.72 + rng.choice([0.0, 1e-5, -1e-5, 3e-5, -3e-5, 1e-4, -1e-4]))
    return {'delta': f32(rng.choice([rng.uniform(100, 320), rng.uniform(127, 129), rng.uniform(299, 301), rng.uniform(128, 300), 128.0, 300.0, edge, edge, edge]))}


def crashdmg_row(c):
    return [fb(c['delta'])]


def _run_range_out(img, start, end, xmm, writes, out_off):
    from unicorn.x86_const import UC_X86_REG_ESP
    from retail_image import STACK as S
    _run_range(img, start, end, {}, writes, xmm)
    return img.r32(S - 0x1000 + out_off)


def crashdmg_server(img, c):
    img.reset_heap()
    d = int.from_bytes(struct.pack('<f', c['delta']), 'little')
    one28 = int.from_bytes(struct.pack('<f', 128.0), 'little')
    return _run_range_out(img, 0x0084a012, 0x0084a071, {0: d, 1: one28}, {0x10: b'\0\0\0\0'}, 0x10)


def crashdmg_t6mp(img, c):
    img.reset_heap()
    d = int.from_bytes(struct.pack('<f', c['delta']), 'little')
    return _run_range_out(img, 0x00941886, 0x0094190a, {0: d}, {0x1c: b'\0\0\0\0'}, 0x1c)


# ---- Dtp_AirMove (server 0x00833980: esi = ps, pm at [esp+4]; t6mp 0x0050eb50: ps, pm on the stack) ---------------------------------------
SERVER_DTPAIR, T6MP_DTPAIR = 0x00833980, 0x0050eb50
DA_SERVER = {'on': 0x023cc46c, 'apex': 0x023cc47c}
DA_T6MP = {'on': 0x03231648, 'apex': 0x03231658}


def dtpair_case(rng):
    oz = f32(rng.choice([0.0, rng.uniform(-300, 300), rng.uniform(0, 0.01), rng.uniform(-0.01, 0.01)]))
    ulp = 3.814697265625e-06
    return {'oz': oz, 'vz': f32(rng.choice([oz + 39.0, f32(oz + 39.0), f32(oz + 39.0), f32(f32(oz + 39.0) + ulp), f32(f32(oz + 39.0) - ulp), rng.uniform(-100, 400)])),
            'vel': f32(rng.choice([55.0, -30.0, 0.0, 200.0])), 'jt': rng.choice([0, 1000, -500]), 'time': rng.choice([1000, 1200, 1399, 1400, 1401, 1800, 5000]),
            'apex': rng.choice([400, 250, 0]), 'on': rng.choice([1, 1, 1, 0])}


def dtpair_row(c):
    return [fb(c['oz']), fb(c['vz']), c['jt'], c['time'], c['apex'], c['on'], fb(c['vel'])]


def _dvar_raw(img, kind, value, glob):
    d = img.alloc(0x40)
    img.w32(d + 0x10, kind)
    img.w32(d + 0x18, value)
    img.w32(glob, d)


def dtpair_server(img, c):
    img.reset_heap()
    ps, pm = img.alloc(PS_SIZE), img.alloc(0x100)
    img.w32(pm + 4, c['time'])
    img.wf(ps + 0xc4, c['oz']); img.wf(ps + 0x30, c['vz']); img.wf(ps + 0x3c, c['vel']); img.w32(ps + 0xc0, c['jt'])
    _dvar_raw(img, 1, c['on'], DA_SERVER['on'])
    _dvar_raw(img, 6, c['apex'], DA_SERVER['apex'])
    img.call(SERVER_DTPAIR, args=[pm], regs={'esi': ps})
    return img.rfbits(ps + 0x3c, 1)


def dtpair_t6mp(img, c):
    img.reset_heap()
    ps, pm = img.alloc(PS_SIZE), img.alloc(0x100)
    img.w32(pm + 4, c['time'])
    img.wf(ps + 0xc4, c['oz']); img.wf(ps + 0x30, c['vz']); img.wf(ps + 0x3c, c['vel']); img.w32(ps + 0xc0, c['jt'])
    _dvar_raw(img, 1, c['on'], DA_T6MP['on'])
    _dvar_raw(img, 6, c['apex'], DA_T6MP['apex'])
    img.call(T6MP_DTPAIR, [ps, pm])
    return img.rbits(ps + 0x3c, 1)


# ---- Dtp_ReduceFriction (server 0x008337b0: esi = pm, eax = ps; t6mp 0x00652640: stack pm, ps). PM_trace (server 0x00846c80, t6mp 0x005ae790) is
# replaced by a hook that writes the case's fraction into the trace_t (arg 1, fraction at +0x10). ----------------------------------------------
SERVER_DTPFRIC, T6MP_DTPFRIC = 0x008337b0, 0x00652640
SERVER_PMTRACE, T6MP_PMTRACE = 0x00846c80, 0x005ae790
DF_SERVER = {'dur': 0x023cc48c, 'add': 0x023cc474}
DF_T6MP = {'dur': 0x03231668, 'add': 0x03231650}
_trace_fraction = {}


def _hook_trace(img, address):
    if not _once(img, address, 'trace'):
        return
    from unicorn import UC_HOOK_CODE
    from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP
    import struct as st

    def hook(uc, addr, size, ud):
        if addr == address:
            esp = uc.reg_read(UC_X86_REG_ESP)
            ret, _pm, trace = st.unpack('<III', bytes(uc.mem_read(esp, 12)))
            uc.mem_write(trace + 0x10, st.pack('<f', _trace_fraction[id(img)]))
            uc.reg_write(UC_X86_REG_ESP, esp + 4)
            uc.reg_write(UC_X86_REG_EIP, ret)
    img.uc.hook_add(UC_HOOK_CODE, hook, begin=address, end=address)


def dtpfric_case(rng):
    return {'jt': rng.choice([-1000, -300, -299, -10, -1, 0, 5]), 'time': rng.choice([1000, 1200, 1300, 1301, 1500, 2000, rng.randint(900, 1800)]),
            'dur': f32(rng.choice([300.0, 250.0, 600.0, f32(rng.uniform(100, 700))])), 'add': f32(rng.choice([0.0, 0.0, 50.0, f32(rng.uniform(0, 200))])),
            'frac': f32(rng.choice([1.0, 1.0, 0.0, 0.5, 0.25])), 'vel': [f32(rng.uniform(-300, 300)) for _ in range(3)], 'flags': rng.choice([0x200000, 0x200000 | 1])}


def dtpfric_row(c):
    return [c['jt'], c['time'], fb(c['dur']), fb(c['add']), fb(c['frac'])] + [fb(x) for x in c['vel']] + [c['flags']]


def _dtpfric_fill(img, ps, pm, c):
    img.write(ps, b'\0' * 0x600)
    img.write(pm, b'\0' * 0x300)
    img.w32(pm, ps)
    img.w32(pm + 4, c['time'])
    img.w32(ps + 0xc0, c['jt'])
    img.w32(ps + PM_FLAGS, c['flags'])
    img.wf(ps + 0x34, *c['vel'])
    img.w32(ps + 0x4d4, 0x7777)


def _dtpfric_out(img, ps, ret_bits):
    return [ret_bits, img.r32(ps + 0xc0), img.r32(ps + PM_FLAGS), img.r32(ps + 0x4d4)] + img.rfbits(ps + 0x34, 3) if hasattr(img, 'rfbits') else None


def dtpfric_server(img, c):
    _hook_trace(img, SERVER_PMTRACE)
    _trace_fraction[id(img)] = c['frac']
    img.reset_heap()
    ps, pm = img.alloc(PS_SIZE), img.alloc(0x300)
    _dtpfric_fill(img, ps, pm, c)
    _fake_dvar(img, DF_SERVER['dur'], c['dur'])
    _fake_dvar(img, DF_SERVER['add'], c['add'])
    img.call(SERVER_DTPFRIC, regs={'esi': pm, 'eax': ps})
    ret = img.xmm(0) & 0xffffffff
    ret = db(struct.unpack('<f', struct.pack('<I', ret))[0])
    return [ret, img.r32(ps + 0xc0), img.r32(ps + PM_FLAGS), img.r32(ps + 0x4d4)] + img.rfbits(ps + 0x34, 3)


def dtpfric_t6mp(img, c):
    _hook_trace(img, T6MP_PMTRACE)
    _trace_fraction[id(img)] = c['frac']
    img.reset_heap()
    ps, pm = img.alloc(PS_SIZE), img.alloc(0x300)
    _dtpfric_fill(img, ps, pm, c)
    img.w32(DF_T6MP['dur'], img.fake_dvar(2, c['dur']))
    img.w32(DF_T6MP['add'], img.fake_dvar(2, c['add']))
    img.call(T6MP_DTPFRIC, [pm, ps])
    return [db(img.st0()), img.r32(ps + 0xc0), img.r32(ps + PM_FLAGS), img.r32(ps + 0x4d4)] + img.rbits(ps + 0x34, 3)


# ---- Dtp_Start (server 0x00833520: eax = pml, stack pm; t6mp 0x0093cc70: eax = pml, stack pm). BG_AnimScriptEvent (server 0x0082e450, t6mp
# 0x00453db0) is skipped. ------------------------------------------------------------------------------------------------------------------
SERVER_DTPSTART, T6MP_DTPSTART = 0x00833520, 0x0093cc70
SERVER_ANIMEVENT, T6MP_ANIMEVENT = 0x0082e450, 0x00453db0
DS2_SERVER = {'on': 0x023cc46c, 'mult': 0x023cc488}
DS2_T6MP = {'on': 0x03231648, 'mult': 0x03231664}


def dtpstart_case(rng):
    return {'grav': rng.choice([800, 800, 1000, 600, rng.randint(1, 2000)]), 'oz': f32(rng.uniform(-200, 500)), 'time': rng.randint(0, 100000),
            'on': rng.choice([1, 1, 0]), 'mult': f32(rng.choice([2.0, 1.0, 1.5, rng.uniform(0, 4)])), 'flags': rng.choice([1, 0x40, 0x2000000 | 0x4080])}


def dtpstart_row(c):
    return [c['grav'], fb(c['oz']), c['time'], c['on'], fb(c['mult']), c['flags']]


def dtpstart_server(img, c):
    if ('skip', id(img)) not in _hooked:
        _skip_function(img, SERVER_ANIMEVENT)
        _hooked.add(('skip', id(img)))
    img.reset_heap()
    ps, pm, pml = img.alloc(PS_SIZE), img.alloc(0x300), img.alloc(0x200)
    img.w32(pm, ps); img.w32(pm + 4, c['time'])
    img.w32(ps + 0x8c, c['grav']); img.wf(ps + 0x30, c['oz']); img.w32(ps + PM_FLAGS, c['flags'])
    img.w32(pml + 0x2c, 9); img.w32(pml + 0x30, 9); img.w32(pml + 0x34, 9); img.w32(ps + 0x1c, 99)
    _dvar_raw(img, 1, c['on'], DS2_SERVER['on'])
    _fake_dvar(img, DS2_SERVER['mult'], c['mult'])
    img.call(SERVER_DTPSTART, args=[pm], regs={'eax': pml})
    return [img.r32(ps + 0x3c), img.r32(ps + 0xc0), img.r32(ps + PM_FLAGS), img.r32(ps + 0x1c), img.r32(ps + 0xc4), img.r32(ps + 0xa4),
            img.r32(pml + 0x2c), img.r32(pml + 0x30), img.r32(pml + 0x34)]


def dtpstart_t6mp(img, c):
    if ('skip', id(img)) not in _hooked:
        _skip_function(img, T6MP_ANIMEVENT)
        _hooked.add(('skip', id(img)))
    img.reset_heap()
    ps, pm, pml = img.alloc(PS_SIZE), img.alloc(0x300), img.alloc(0x200)
    img.w32(pm, ps); img.w32(pm + 4, c['time'])
    img.w32(ps + 0x8c, c['grav']); img.wf(ps + 0x30, c['oz']); img.w32(ps + PM_FLAGS, c['flags'])
    img.w32(pml + 0x2c, 9); img.w32(pml + 0x30, 9); img.w32(pml + 0x34, 9); img.w32(ps + 0x1c, 99)
    _dvar_raw(img, 1, c['on'], DS2_T6MP['on'])
    img.w32(DS2_T6MP['mult'], img.fake_dvar(2, c['mult']))
    img.call(T6MP_DTPSTART, [pm], regs={'eax': pml})
    return [img.r32(ps + 0x3c), img.r32(ps + 0xc0), img.r32(ps + PM_FLAGS), img.r32(ps + 0x1c), img.r32(ps + 0xc4), img.r32(ps + 0xa4),
            img.r32(pml + 0x2c), img.r32(pml + 0x30), img.r32(pml + 0x34)]


# ---- WalkMove's sprint strafe scale, as a code range (server 0x00849920..0x0084993a: edi = pm; t6mp 0x009473db..0x009473f4: esi = pm) ------
def sprintscale_case(rng):
    return {'right': rng.choice([rng.randint(-128, 127), 127, -127, -128, 100, 3, 0])}


def sprintscale_row(c):
    return [c['right']]


def sprintscale_server(img, c):
    img.reset_heap()
    pm = img.alloc(0x300)
    img.write(pm + 0x29, struct.pack('<b', c['right']))
    _run_range(img, 0x00849920, 0x0084993a, {'edi': pm}, {})
    return img.read(pm + 0x29, 1)[0]


def sprintscale_t6mp(img, c):
    img.reset_heap()
    pm = img.alloc(0x300)
    img.write(pm + 0x29, struct.pack('<b', c['right']))
    _run_range(img, 0x009473db, 0x009473f4, {'esi': pm}, {})
    return img.read(pm + 0x29, 1)[0]


# ---- PM_WalkMove as a whole function (server 0x008498f0, t6mp 0x009473b0; both stack pm, pml). Real callees (Jump_Check, Dtp_Update with dtp off,
# Friction, CmdScale_Walk, DamageScale_Walk, GetEffectiveStance, Accelerate, DoSlideAdjustments, ProjectVelocity, SetMovementDir) over fake dvars;
# PM_StepSlideMove (server 0x008561d0, t6mp 0x005d9630) and CM_GetWaterForce (server 0x0065f0e0, t6mp 0x00630050) are hooked. -------------------
SERVER_WALK, T6MP_WALK = 0x008498f0, 0x009473b0
SERVER_GETWATERFORCE, T6MP_GETWATERFORCE = 0x0065f0e0, 0x00630050
WALK_SERVER = {'stop': 0x023e8158, 'slide': 0x023ea528, 'wish': 0x023e8128, 'cap': 0x023ea41c, 'inv': 0x023e8110, 'accel': 0x023e817c, 'swish': 0x023ea450,
               'strafe': 0x023ea4e8, 'back': 0x023ea3e8, 'dmax': 0x023ea424, 'dmin': 0x023ea328}
WALK_T6MP = {'stop': 0x0324d630, 'slide': 0x0324fa00, 'wish': 0x0324d600, 'cap': 0x0324f8f0, 'inv': 0x0324d5e8, 'accel': 0x0324d654, 'swish': 0x0324f924,
             'strafe': 0x0324f9bc, 'back': 0x0324f8bc, 'dmax': 0x0324f8f8, 'dmin': 0x0324f7fc}
WALK_STAND_SERVER, WALK_STAND_T6MP = 0x023ea350, 0x0324f824
WALK_DTP_SERVER, WALK_DTP_T6MP = 0x023cc468, 0x03231644
WALK_FLOATS = {'stop': 100.0, 'slide': 0.5, 'wish': 100.0, 'cap': 320.0, 'inv': 333.0, 'accel': 4.0, 'swish': 80.0, 'strafe': 0.8, 'back': 0.7, 'dmax': 750.0, 'dmin': 0.5}


def _unit(rng):
    import math
    while True:
        v = [rng.uniform(-1, 1) for _ in range(3)]
        n = math.sqrt(sum(c * c for c in v))
        if n > 0.05:
            return [f32(c / n) for c in v]


def walk_case(rng):
    import math
    ang = rng.uniform(0, 6.2831853)
    fwd = [f32(math.cos(ang) * 0.99), f32(math.sin(ang) * 0.99), f32(rng.uniform(-0.1, 0.1))]
    rgt = [f32(math.sin(ang) * 0.99), f32(-math.cos(ang) * 0.99), f32(rng.uniform(-0.1, 0.1))]
    nz = rng.choice([1.0, 0.95, 0.9, f32(rng.uniform(0.7, 1.0))])
    nr = math.sqrt(max(0.0, 1 - nz * nz)); na = rng.uniform(0, 6.28)
    return {
        'fwd': rng.choice([0, 127, -127, 64, -64, rng.randint(-127, 127)]), 'right': rng.choice([0, 127, -127, 64, rng.randint(-127, 127)]),
        'flags': rng.choice([0, 0, 0x8000, 0x80, 0x40, 0x40000000, 0x100, 0x8000 | 0x80, 1]), 'speed': rng.choice([190, 190, 250, rng.randint(50, 400)]),
        'gravity': rng.choice([800, 800, 600]), 'dmg': rng.choice([0, 0, 100, 400, rng.randint(1, 800)]), 'vht': rng.choice([60, 60, 40, 11, 22, 0]),
        'water': rng.choice([0, 0, 0, 1, 2, 3]), 'leanf': rng.choice([0.0, 0.0, 0.5, -1.0]), 'msm': rng.choice([1.0, 1.0, 0.8, f32(rng.uniform(0.5, 1.5))]),
        'vel': [f32(rng.uniform(-300, 300)), f32(rng.uniform(-300, 300)), f32(rng.uniform(-50, 50))],
        'pf': fwd, 'pr': rgt, 'frametime': f32(rng.choice([0.016, 0.0078125, 0.033])),
        'normal': [f32(nr * math.cos(na)), f32(nr * math.sin(na)), f32(nz)], 'sflags': rng.choice([0, 0, 2]),
        'dv': dict(WALK_FLOATS, stop=rng.choice([100.0, 80.0]), strafe=rng.choice([0.8, 1.0, f32(rng.uniform(0.5, 1.2))]), back=rng.choice([0.7, 1.0, f32(rng.uniform(0.5, 1.2))]),
                   dmin=rng.choice([0.0, 0.5, 0.25]), dmax=rng.choice([750.0, 500.0]), slide=rng.choice([0.5, 1.0])),
    }


def walk_row(c):
    keys = sorted(c['dv'])
    return ([c['fwd'], c['right'], c['flags'], c['speed'], c['gravity'], c['dmg'], c['vht'], c['water'], fb(c['leanf']), fb(c['msm'])] +
            [fb(x) for x in c['vel']] + [fb(x) for x in c['pf']] + [fb(x) for x in c['pr']] + [fb(c['frametime'])] +
            [fb(x) for x in c['normal']] + [c['sflags']] + [fb(c['dv'][k]) for k in keys])


def _walk_fill(img, ps, pml, pm, c):
    img.write(ps, b'\0' * 0x600)
    img.write(pml, b'\0' * 0x100)
    img.write(pm, b'\0' * 0x300)
    img.w32(pm, ps)
    img.write(pm + 0x28, struct.pack('<bb', c['fwd'], c['right']))
    img.w32(ps + PM_FLAGS, c['flags'])
    img.w32(ps + 0x94, c['speed'])
    img.w32(ps + 0x8c, c['gravity'])
    img.w32(ps + 0xe4, c['dmg'])
    img.w32(ps + 0x204, c['vht'])
    img.w32(ps + WATERLEVEL, c['water'])
    img.wf(ps + 0x90, c['leanf'])
    img.wf(ps + 0x50c, c['msm'])
    img.wf(ps + VELOCITY, *c['vel'])
    img.wf(pml + 0x00, *c['pf'])
    img.wf(pml + 0x0c, *c['pr'])
    img.wf(pml + 0x24, c['frametime'])
    img.w32(pml + 0x2c, 1)
    img.w32(pml + 0x30, 1)
    img.wf(pml + 0x40, *c['normal'])
    img.w32(pml + 0x54, c['sflags'])


def _walk_out(img, ps, pm, pml):
    return ([img.r32(ps + 0x34 + 4 * i) for i in range(3)] + [img.r32(ps + 0xe4), img.r32(ps + PM_FLAGS), img.read(pm + 0x29, 1)[0]] +
            [img.r32(pml + 4 * i) for i in range(6)] + [img.r32(ps + 0x8c)])


def _walk_prepare(img, server, c):
    if ('walk', id(img)) not in _hooked:
        _hooked.add(('walk', id(img)))
        _skip_function(img, SERVER_STEPSLIDE if server else T6MP_STEPSLIDE)
        _stub_return(img, SERVER_GETWATERFORCE if server else T6MP_GETWATERFORCE, 0)
    # bg_weaponVariantDefs: every slot a zeroed variant whose weapDef (+8) and attachment table (+0x18) are zeroed blocks.
    arr = 0x023f8448 if server else 0x0326dd88
    variant = img.alloc(0x1000); img.w32(variant + 8, img.alloc(0x1000)); img.w32(variant + 0x18, img.alloc(0x1000))
    for i in range(256):
        img.w32(arr + 4 * i, variant)
    g = WALK_SERVER if server else WALK_T6MP
    for k, v in c['dv'].items():
        if k not in g:
            continue
        if server:
            _fake_dvar(img, g[k], v)
        else:
            img.w32(g[k], img.fake_dvar(2, v))
    if server:
        _dvar_raw(img, 6, 60, WALK_STAND_SERVER); _dvar_raw(img, 1, 0, WALK_DTP_SERVER)
    else:
        _dvar_raw(img, 6, 60, WALK_STAND_T6MP); _dvar_raw(img, 1, 0, WALK_DTP_T6MP)


def walk_server(img, c):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x300)
    _walk_fill(img, ps, pml, pm, c)
    _walk_prepare(img, True, c)
    img.call(SERVER_WALK, args=[pm, pml])
    return _walk_out(img, ps, pm, pml)


def walk_t6mp(img, c):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x300)
    _walk_fill(img, ps, pml, pm, c)
    _walk_prepare(img, False, c)
    img.call(T6MP_WALK, [pm, pml])
    return _walk_out(img, ps, pm, pml)


# ---- PM_AirMove (server 0x008490b0, t6mp 0x009470d0) and PM_SwimMove (server 0x00849520, t6mp 0x00945320) as whole functions: the walk harness's callees, with
# PM_StepSlideMove / CM_GetWaterForce hooked. ---------------------------------------------------------------------------------------------------------
SERVER_AIR, T6MP_AIR = 0x008490b0, 0x009470d0
SERVER_SWIM, T6MP_SWIM = 0x00849520, 0x00945320
EXTRA_SERVER = {'spect': 0x023ea384, 'water': 0x023e810c}
EXTRA_T6MP = {'spect': 0x0324f858, 'water': 0x0324d5e4}


def air_case(rng, swim=False):
    c = walk_case(rng)
    c['pmtype'] = rng.choice([0, 0, 0, 5]) if not swim else 0
    c['plane'] = rng.choice([0, 0, 1])
    c['dv'] = dict(c['dv'], spect=rng.choice([2.0, 1.0, 3.5]), water=rng.choice([0.5, 0.8, 1.0, f32(rng.uniform(0.2, 1.5))]))
    if swim:
        c['water'] = rng.choice([1, 2, 3, 4, 5])
        c['flags'] = rng.choice([0, 0, 0x8000, 0x80, 0x40])
        c['up'] = [f32(rng.uniform(-0.3, 0.3)), f32(rng.uniform(-0.3, 0.3)), f32(rng.uniform(0.9, 1.0))]
    else:
        c['flags'] &= ~0x200000
        c['up'] = [0.0, 0.0, 1.0]
    return c


def air_row(c):
    keys = sorted(c['dv'])
    return walk_row(dict(c, dv={k: c['dv'][k] for k in sorted(c['dv'])}))[:-len(c['dv'])] + [c['pmtype'], c['plane']] + [fb(x) for x in c['up']] + [fb(c['dv'][k]) for k in keys]


def _air_run(img, server, c, fn):
    img.reset_heap()
    ps, pml, pm = img.alloc(PS_SIZE), img.alloc(0x100), img.alloc(0x300)
    _walk_fill(img, ps, pml, pm, c)
    img.w32(ps + PM_TYPE, c['pmtype'] if 'pmtype' in c else 0)
    img.w32(pml + 0x30, c.get('plane', 1))
    img.wf(pml + 0x18, *c['up'])
    _walk_prepare(img, server, c)
    g = EXTRA_SERVER if server else EXTRA_T6MP
    for k in ('spect', 'water'):
        if server:
            _fake_dvar(img, g[k], c['dv'][k])
        else:
            img.w32(g[k], img.fake_dvar(2, c['dv'][k]))
    if server:
        img.call(fn, args=[pm, pml])
    else:
        img.call(fn, [pm, pml])
    return _walk_out(img, ps, pm, pml)


def air_server(img, c): return _air_run(img, True, c, SERVER_AIR)
def air_t6mp(img, c): return _air_run(img, False, c, T6MP_AIR)
def swim_server(img, c): return _air_run(img, True, c, SERVER_SWIM)
def swim_t6mp(img, c): return _air_run(img, False, c, T6MP_SWIM)


# ---- Dtp_Update (server 0x00833bf0: eax = pm, stack pml; t6mp 0x005595f0: stack pm, pml) and Dtp_CheckForEnd (server 0x008336c0: esi = pm; t6mp 0x0051b2b0:
# stack pm) with the real IsDtp / Start / CalcSurfaceType; BG_AnimScriptEvent is skipped. ---------------------------------------------------------------
SERVER_DTPUPDATE, T6MP_DTPUPDATE = 0x00833bf0, 0x005595f0
SERVER_DTPEND, T6MP_DTPEND = 0x008336c0, 0x0051b2b0
DU_SERVER = {'min': 0x023cc498, 'exh': 0x023cc484, 'start': 0x023cc490, 'mult': 0x023cc488}
DU_T6MP = {'min': 0x03231674, 'exh': 0x03231660, 'start': 0x0323166c, 'mult': 0x03231664}


def dtpupdate_case(rng):
    t = rng.choice([5000, 6000, 20000])
    return {
        'flags': rng.choice([0, 0, 0x200000, 0x200000, 0x1, 0x2000000]), 'jt': rng.choice([-2000, -50, 0, 500, 4000]),
        'time': t, 'lsend': rng.choice([t, t, t - 1]), 'lsstart': rng.choice([t - 100, t - 250, t - 251, t - 2000]), 'ldtp': rng.choice([t - 100, t - 1500, t - 1501, t - 4000, t + 100]),
        'btn': rng.choice([0x80000, 0x80000, 0]), 'vel': [f32(rng.choice([0.0, rng.uniform(-300, 300), 2.0])) for _ in range(3)],
        'grav': rng.choice([800, 600]), 'oz': f32(rng.uniform(-100, 300)), 'on': rng.choice([1, 1, 1, 0]),
        'dv': {'min': f32(rng.choice([3.16, 10.0, 0.0, 100.0])), 'exh': f32(rng.choice([1500.0, 1000.0, f32(rng.uniform(0, 3000))])),
               'start': f32(rng.choice([250.0, 100.0, f32(rng.uniform(0, 600))])), 'mult': f32(rng.choice([2.0, 1.0]))},
        'newtraj': rng.choice([1, 0]), 'water': rng.choice([0, 0, 2]), 'sflags': rng.choice([0, 0x1000000, 0x2000, rng.randint(0, 0x3f) << 20]),
    }


def dtpupdate_row(c):
    return [c['flags'], c['jt'], c['time'], c['lsend'], c['lsstart'], c['ldtp'], c['btn']] + [fb(x) for x in c['vel']] + [c['grav'], fb(c['oz']), c['on'],
            fb(c['dv']['min']), fb(c['dv']['exh']), fb(c['dv']['start']), fb(c['dv']['mult']), c['newtraj'], c['water'], c['sflags']]


def _dtp_fill(img, ps, pm, pml, c):
    img.write(ps, b'\0' * 0x600); img.write(pm, b'\0' * 0x300); img.write(pml, b'\0' * 0x100)
    img.w32(pm, ps); img.w32(pm + 4, c['time']); img.w32(pm + 0xc, c['btn'])
    img.w32(ps + PM_FLAGS, c['flags']); img.w32(ps + 0xc0, c['jt']); img.w32(ps + 0x4c4, c['lsend']); img.w32(ps + 0x4c0, c['lsstart'])
    img.w32(ps + 0x4d4, c['ldtp']); img.wf(ps + 0x34, *c['vel']); img.w32(ps + 0x8c, c['grav']); img.wf(ps + 0x30, c['oz']); img.w32(ps + WATERLEVEL, c['water'])
    img.w32(pml + 0x54, c['sflags'])


def _dtp_prepare(img, server, c):
    _skip_function(img, SERVER_ANIMEVENT if server else T6MP_ANIMEVENT)
    arr = 0x023f8448 if server else 0x0326dd88
    variant = img.alloc(0x1000); img.w32(variant + 8, img.alloc(0x1000)); img.w32(variant + 0x18, img.alloc(0x1000))
    for i in range(256):
        img.w32(arr + 4 * i, variant)
    g = DU_SERVER if server else DU_T6MP
    dtp = WALK_DTP_SERVER if server else WALK_DTP_T6MP
    traj = DS2_SERVER['on'] if server else DS2_T6MP['on']
    _dvar_raw(img, 1, c['on'], dtp); _dvar_raw(img, 1, c['newtraj'], traj)
    for k in ('min', 'exh', 'start', 'mult'):
        if server:
            _fake_dvar(img, g[k], c['dv'][k])
        else:
            img.w32(g[k], img.fake_dvar(2, c['dv'][k]))


def _dtp_out(img, ps, ret):
    return [ret, img.r32(ps + PM_FLAGS), img.r32(ps + 0x3c), img.r32(ps + 0x34), img.r32(ps + 0x38), img.r32(ps + 0xc0), img.r32(ps + 0x4d4), img.r32(ps + 0xc4),
            img.r32(ps + 0x1c), img.r32(ps + 0xa4), img.r32(ps + 0x158) & 0xffff] + [img.r32(ps + 0x15c + 4 * i) for i in range(4)]  # event types only: the parms are Dtp_CalcSurfaceType's table lookups


def dtpupdate_server(img, c):
    img.reset_heap()
    ps, pm, pml = img.alloc(PS_SIZE), img.alloc(0x300), img.alloc(0x100)
    _dtp_fill(img, ps, pm, pml, c); _dtp_prepare(img, True, c)
    ret = img.call(SERVER_DTPUPDATE, args=[pml], regs={'eax': pm}) & 0xffffffff
    return _dtp_out(img, ps, ret)


def dtpupdate_t6mp(img, c):
    img.reset_heap()
    ps, pm, pml = img.alloc(PS_SIZE), img.alloc(0x300), img.alloc(0x100)
    _dtp_fill(img, ps, pm, pml, c); _dtp_prepare(img, False, c)
    ret = img.call(T6MP_DTPUPDATE, [pm, pml]) & 0xffffffff
    return _dtp_out(img, ps, ret)


def dtpend_server(img, c):
    img.reset_heap()
    ps, pm, pml = img.alloc(PS_SIZE), img.alloc(0x300), img.alloc(0x100)
    _dtp_fill(img, ps, pm, pml, c); _dtp_prepare(img, True, c)
    img.call(SERVER_DTPEND, regs={'esi': pm})
    return _dtp_out(img, ps, 0)


def dtpend_t6mp(img, c):
    img.reset_heap()
    ps, pm, pml = img.alloc(PS_SIZE), img.alloc(0x300), img.alloc(0x100)
    _dtp_fill(img, ps, pm, pml, c); _dtp_prepare(img, False, c)
    img.call(T6MP_DTPEND, [pm])
    return _dtp_out(img, ps, 0)
