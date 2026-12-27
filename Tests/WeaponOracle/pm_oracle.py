"""PM-level differential oracle for the shared weapon state machine: runs the retail dedicated server's PM_Weapon family
(unicorn, the weapon routines only, never the game) over a sequence of commands and records the playerState after each step.

  python pm_oracle.py <meta.json> <regions.bin> <cases.bin> <results.bin>

meta.json / regions.bin are the weapon image `BlackOps2CSharpTests weapons <install> --pm-oracle` writes (see bg_oracle.py).
cases.bin is written by T6PmWeaponOracle (little endian):
  u32 'PMC1', u32 caseCount, then per case
    u32 stepCount, u32 sessionMode (sSessionModeState), u32 clientPlatform, u32 psSize, ps bytes,
    u32 dvarOverrides {u32 nameLen, name, f64 value}*,
    stepCount x step { cmd[68], oldcmd[68], i32 msec, f32 frametime, i32 almostGroundPlane, i32 proneChange,
                       i32 localClientNum, u32 hostMigration,
                       plant {f32 fraction, u32 sflags, u32 contents, i32 hitId},
                       down {f32 fraction, u32 sflags, u32 startSolid}, ptrace {f32 fraction, u32 allSolid, u32 startSolid}, groundNormal {f32 x3},
                       u32 pokeCount, {u32 psOffset, u32 value}* }
results.bin: per case per step: u32 status (0 ok, 1 Com_Error, 2 emulator error), ps bytes, u32 logCount, logCount x 9 x i32.

The stubbed externals (the animation script, the traces, the console) are hooked; every call is logged so the managed port
is compared on its outside effects as well as on the playerState.
"""
import json
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'GjkOracle'))
from retail_image import RetailImage  # noqa: E402
from unicorn import UC_HOOK_BLOCK, UC_HOOK_CODE, UcError  # noqa: E402
from unicorn.x86_const import (UC_X86_REG_EAX, UC_X86_REG_EDI, UC_X86_REG_EIP, UC_X86_REG_ESP,  # noqa: E402
                               UC_X86_REG_ESI, UC_X86_REG_EDX)

meta = json.load(open(sys.argv[1]))
regions = open(sys.argv[2], 'rb').read()
cases = open(sys.argv[3], 'rb').read()
img = RetailImage()
uc = img.uc

uc.mem_map(0x40000000, 0x01000000)
count, = struct.unpack_from('<i', regions, 0)
pos = 4
for _ in range(count):
    address, length = struct.unpack_from('<Ii', regions, pos)
    pos += 8
    uc.mem_write(address, regions[pos:pos + length])
    pos += length

TABLE = img.addr('?bg_weaponVariantDefs@@3PAPAUWeaponVariantDef@@A')
DEFAULT_ATTACHMENT = img.addr('?bg_weaponAttachmentDefault@@3PAUWeaponAttachment@@A')
for index, address in enumerate(meta['variants']):
    img.w32(TABLE + 4 * index, address)
img.w32(DEFAULT_ATTACHMENT, meta['defaultAttachment'])
img.w32(img.addr('?bg_lastParsedWeaponIndex@@3IA'), meta['lastParsed'])
# g_playerAnimTypeIndex_sniper / _sniper_rearclip are file statics: the addresses PM_UpdateAimDownSightLerp compares against
img.w32(0x023f9148, meta['sniper'])
img.w32(0x023fa4d0, meta['sniperRearclip'])

SESSION = 0x026647c8
PLATFORM = 0x02670c58
HOST_MIGRATION = 0x01740640
PMOVE_HANDLERS = 0x00bb4df0  # &pmoveHandlers[0].getPlayerWeapon (the array is indexed handler * 36)
GET_PLAYER_WEAPON = 0x0062d5d0
PS_SIZE = 0x2a08

# ---- dvars: dvar_t structs (type at +0x10, current value at +0x18) behind the retail pointers -------------------------------
KIND_TYPE = {'b': 1, 'f': 2, 'i': 6}
dvars = {}


# dvar globals the map file does not name (found by the routines that read them)
UNNAMED_DVARS = {'mantle_enable': 0x023e80d0}


def find_dvar_symbol(name):
    if name in UNNAMED_DVARS:
        return UNNAMED_DVARS[name]
    for candidate in (f'?{name}@@3PBUdvar_t@@B', f'?{name}@@3PAUdvar_t@@A'):
        if candidate in img.symbols:
            return img.symbols[candidate]
    return None


def set_dvar_value(name, value):
    address, kind = dvars[name]
    if kind == 'b':
        img.write(address + 0x18, bytes([1 if value else 0]) + b'\0\0\0')
    elif kind == 'i':
        img.write(address + 0x18, struct.pack('<i', int(value)))
    else:
        img.write(address + 0x18, struct.pack('<f', value))


missing = []
for entry in meta['dvars']:
    name, kind, value = entry['name'], entry['kind'], entry['value']
    symbol = find_dvar_symbol(name)
    if symbol is None:
        missing.append(name)
        continue
    struct_address = img.alloc(0x60)
    img.w32(struct_address + 0x10, KIND_TYPE[kind])
    img.w32(symbol, struct_address)
    dvars[name] = (struct_address, kind)
    set_dvar_value(name, value)
if missing:
    print('dvar symbols not found:', missing)

# pmoveHandlers[1].getPlayerWeapon = G_GetPlayerWeapon (the server's: BG_GetViewmodelWeaponIndex for a non-turret player)
img.w32(PMOVE_HANDLERS + 36 * 1, GET_PLAYER_WEAPON)
# the other handler slot the weapon code can reach is not wired: a call through it faults (loud)

# ---- stubs for the externals --------------------------------------------------------------------------------------------------
state = {'log': [], 'step': None, 'comerror': False}


def reg(r):
    return uc.reg_read(r)


def arg(index):
    """The index-th (0-based) 32-bit stack argument of the hooked function (return address at esp)."""
    return img.r32(reg(UC_X86_REG_ESP) + 4 + 4 * index)


def do_return(eax=None):
    esp = reg(UC_X86_REG_ESP)
    ret = img.r32(esp)
    uc.reg_write(UC_X86_REG_ESP, esp + 4)
    if eax is not None:
        uc.reg_write(UC_X86_REG_EAX, eax & 0xffffffff)
    uc.reg_write(UC_X86_REG_EIP, ret)


def log(kind, *values):
    row = [kind] + [int(v) & 0xffffffff for v in values]
    row += [0] * (9 - len(row))
    state['log'].append(row)


def fbits(a):
    return img.r32(a)


def hook_anim_script_event(uc_, address, size, user):
    # BG_AnimScriptEvent(pm in eax, event, isContinue, force, holdrand*), cdecl
    log(1, arg(0), arg(1), arg(2))
    do_return(0)


def hook_pm_trace(uc_, address, size, user):
    # PM_trace(pm, results, start, mins, maxs, passEntityNum, contentMask) on the stack, end in eax (cdecl otherwise)
    results, start, end = arg(1), arg(2), reg(UC_X86_REG_EAX)
    s = state['step']['plant']
    log(4, fbits(start), fbits(start + 4), fbits(start + 8), fbits(end), fbits(end + 4), fbits(end + 8), arg(5), arg(6))
    img.write(results, b'\0' * 0x38)
    img.write(results + 0x10, struct.pack('<f', s[0]))
    img.w32(results + 0x14, s[1])
    img.w32(results + 0x18, s[2])
    uc.mem_write(results + 0x20, struct.pack('<h', s[3]))
    do_return()


def hook_point_down(uc_, address, size, user):
    # CM_TracePointDown(start in edi, end, contentMask, endpos*, fraction*, normal*), cdecl
    start = reg(UC_X86_REG_EDI)
    end, mask, endpos, fraction, normal = arg(0), arg(1), arg(2), arg(3), arg(4)
    log(5, fbits(start), fbits(start + 4), fbits(start + 8), fbits(end), fbits(end + 4), fbits(end + 8), mask)
    fr, sflags, start_solid = state['step']['down']
    if fraction:
        img.write(fraction, struct.pack('<f', fr))
    if normal:
        img.write(normal, b'\0' * 12)
    one = struct.pack('<f', 1.0)
    if struct.pack('<f', fr) != one and (sflags & 0x3f00000) != 0:
        sx, sy, sz = struct.unpack('<3f', img.read(start, 12))
        ex, ey, ez = struct.unpack('<3f', img.read(end, 12))
        img.write(endpos, struct.pack('<3f', (ex - sx) * fr + sx, (ey - sy) * fr + sy, (ez - sz) * fr + sz))
        do_return(sflags)
    elif start_solid:
        img.write(endpos, img.read(start, 12))
        do_return(sflags)
    else:
        do_return(0)


def hook_player_trace(uc_, address, size, user):
    # PM_playerTrace(pm in edx, passEntityNum in eax, end in esi, results, start, mins, maxs, contentMask), cdecl-ish
    results, start, mask = arg(0), arg(1), arg(4)
    log(6, fbits(start), fbits(start + 4), fbits(start + 8), reg(UC_X86_REG_EAX), mask)
    fr, all_solid, start_solid = state['step']['ptrace']
    img.write(results, b'\0' * 0x38)
    img.write(results + 0x10, struct.pack('<f', fr))
    img.write(results + 0x2a, bytes([1 if start_solid else 0, 1 if all_solid else 0]))
    do_return()


def hook_cbuf(uc_, address, size, user):
    # Cbuf_AddText(localClientNum in eax, text*), cdecl
    text = bytearray()
    p = arg(0)
    while True:
        c = img.read(p, 1)[0]
        if c == 0:
            break
        text.append(c)
        p += 1
    log(2, reg(UC_X86_REG_EAX), sum(text) * 31 + len(text))
    do_return()


def hook_com_error(uc_, address, size, user):
    log(3, arg(0))
    state['comerror'] = True
    uc.emu_stop()


HOOKS = {
    0x0082e450: hook_anim_script_event, 0x00846c80: hook_pm_trace, 0x0065bc40: hook_point_down,
    0x00846d50: hook_player_trace, 0x00661490: hook_cbuf, 0x00666990: hook_com_error,
}
for address, fn in HOOKS.items():
    uc.hook_add(UC_HOOK_CODE, fn, None, address, address)

# ---- coverage: how often each weapon routine of the retail image ran -------------------------------------------------------
import re
WEAPON_ROUTINE = re.compile(r'^\?(PM_Weapon|PM_Update(AimDown|Spin|Scope|Hold|Quick|Charge|Airburst|Sway|Grenade)|PM_Begin|PM_Reload|PM_Set|PM_Get(Weapon)|PM_Detonate|PM_Melee|PM_Hold|PM_IsAds|PM_IsInAir|PM_Continue|PM_Start|PM_Send|PM_Adjust|PM_Add|PM_Allow|PM_Interupt|PM_CheckForReload|Sprint_State|Dtp_State|Slide_State|Deploy_State|Crawl_|ContinuousFire_|ResetCharge|ShotLimit|ShouldFire|TurretNVG|UpdatePending|BurstFire|BG_(CheckIf|SwitchWeapons|PlayDW|CheckForUniversal|IncrementWeapon|IncrementView|SetRiotshield|PlayerWeaponOverheating|GetViewmodel))')
routine_hits = {}
for name, address in img.symbols.items():
    if WEAPON_ROUTINE.match(name):
        routine_hits[name] = 0
        def make(n):
            def hit(uc_, a, s, u):
                routine_hits[n] += 1
            return hit
        uc.hook_add(UC_HOOK_CODE, make(name), None, address, address)

recent_blocks = []


def remember_block(uc_, address, size, user):
    recent_blocks.append(address)
    if len(recent_blocks) > 24:
        del recent_blocks[0]


if os.environ.get('T6_PM_ORACLE_BLOCKS'):
    uc.hook_add(UC_HOOK_BLOCK, remember_block)  # slow: only when chasing an emulator error

# ---- the memory the entry points work on --------------------------------------------------------------------------------------
PS = img.alloc(PS_SIZE)
PM = img.alloc(0xc80)
PML = img.alloc(0xa0)
HOLD_BREATH_PAD = img.alloc(0x100)

ENTRY_ADS_FLAG = 0x008635e0       # edi = pm, eax = pml
ENTRY_ADJUST_SPREAD = 0x00867870  # stack: pm, pml
ENTRY_WEAPON = 0x0086d880         # stack: pm, pml
ENTRY_THRUST = 0x00850c70         # eax = pm, stack: pml

view = memoryview(cases)
offset = 0


def take(fmt):
    global offset
    values = struct.unpack_from(fmt, view, offset)
    offset += struct.calcsize(fmt)
    return values if len(values) > 1 else values[0]


def take_bytes(n):
    global offset
    data = bytes(view[offset:offset + n])
    offset += n
    return data


magic = take('<I')
assert magic == 0x31434d50, 'bad cases file'
case_count = take('<I')
out = bytearray()
for case in range(case_count):
    steps = take('<I')
    session, platform, ps_size = take('<III')
    ps_bytes = take_bytes(ps_size)
    overrides = []
    for _ in range(take('<I')):
        n = take('<I')
        name = take_bytes(n).decode()
        overrides.append((name, take('<d')))
    # base dvar values: restore the meta values, then apply this case's overrides
    for entry in meta['dvars']:
        if entry['name'] in dvars:
            set_dvar_value(entry['name'], entry['value'])
    for name, value in overrides:
        if name in dvars:
            set_dvar_value(name, value)
    img.w32(SESSION, session)
    img.w32(PLATFORM, platform)
    img.write(PS, ps_bytes)
    for step_index in range(steps):
        cmd = take_bytes(68)
        oldcmd = take_bytes(68)
        msec, frametime, almost, prone_change, local_client, host_migration = take('<ifiiiI')
        plant = take('<fIIi')
        down = take('<fII')
        ptrace = take('<fII')
        ground_normal = take('<3f')
        pokes = [take('<II') for _ in range(take('<I'))]
        for poke_offset, poke_value in pokes:
            img.w32(PS + poke_offset, poke_value)
        state['step'] = {'plant': plant, 'down': down, 'ptrace': ptrace}
        state['log'] = []
        state['comerror'] = False
        img.write(PM, b'\0' * 0x400)
        img.w32(PM, PS)
        img.write(PM + 4, cmd)
        img.write(PM + 0x48, oldcmd)
        img.w32(PM + 0x238, prone_change)
        uc.mem_write(PM + 0x26c, bytes([1]))
        img.w32(PM + 0x270, local_client)
        img.write(PML, b'\0' * 0xa0)
        img.wf(PML + 0x24, frametime)
        img.w32(PML + 0x28, msec)
        img.w32(PML + 0x34, almost)
        uc.mem_write(HOST_MIGRATION, bytes([1 if host_migration else 0]))
        status = 0
        try:
            img.call(ENTRY_ADS_FLAG, [], regs={'edi': PM, 'eax': PML})
            if not state['comerror']:
                img.call(ENTRY_ADJUST_SPREAD, [PM, PML])
            if not state['comerror']:
                img.call(ENTRY_THRUST, [PML], regs={'eax': PM})
            if not state['comerror']:
                img.call(ENTRY_WEAPON, [PM, PML])
        except (UcError, RuntimeError) as e:
            status = 2
            if not state['comerror']:
                print('case', case, 'step', step_index, 'emulator error', e, 'eip %08x' % reg(UC_X86_REG_EIP), 'esp %08x' % reg(UC_X86_REG_ESP), 'blocks', ' '.join('%08x' % b for b in recent_blocks[-8:]))
        if state['comerror']:
            status = 1
        out += struct.pack('<I', status)
        out += img.read(PS, PS_SIZE)
        out += struct.pack('<I', len(state['log']))
        for row in state['log']:
            out += struct.pack('<9I', *row)
open(sys.argv[4], 'wb').write(out)
with open(sys.argv[4] + '.coverage.txt', 'w') as coverage_file:
    for name, hits in sorted(routine_hits.items(), key=lambda kv: (kv[1], kv[0])):
        coverage_file.write('%d %s\n' % (hits, name))
print('ok', case_count, 'cases')
