"""Execute the retail bot class builtins of t6mp.exe under Unicorn only; never launch the game or reference rebuild.

python class_oracle.py emits Class/replay.json from E:\\GudStuff\\t6mp.exe (override: T6MP_EXE). The four transactions are
the real routines botsetdefaultclass 008244a0, botclassadditem 008245a0, botclassaddattachment 008247f0 and
botclasssetweaponoption 00824900, run from their entry points with the player/bot prologue in place. Their callees are
intercepted at the call and answered from a per-case model (this is what the oracle does NOT execute: the script
parameter reads, the item-table lookups, the CAC DDL reads and writes, BG_UnlockablesEquipDefaultClass and
BG_UnlockablesSetClassItem). The routines' own control flow runs -- including the inline string compares and I_stricmp --
and the ordered stateful calls (parameter reads, root lookup, loadout reads and writes, equip, set-class-item, errors)
are logged for the C# replay (Class/ClassProgram.cs) to compare against T6BotClassLoadout.
"""
import hashlib
import json
from pathlib import Path
import random
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP, SENTINEL
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

ENTITIES, ENTITY_SIZE, CLIENTS_PTR, CLIENT_SIZE = 0x21ef7c0, 0x31c, 0x291c0c0, 0x4e180
BOT_SLOT, HUMAN_SLOT = 3, 4

image = T6mpImage()
clients = image.alloc(CLIENT_SIZE * 8)
gclients = image.alloc(0x6000 * 8)
image.w32(CLIENTS_PTR, clients)
for n in range(8):
    ent = ENTITIES + n * ENTITY_SIZE
    image.w32(ent, n)
    image.w32(ent + 0x154, gclients + n * 0x6000)
image.w32(clients + BOT_SLOT * CLIENT_SIZE + 0x4028c, 1)
image.write(gclients + HUMAN_SLOT * 0x6000 + 0x5534, b'Alice\0')

HOOKED = {0x4e5920: 'int', 0x54e990: 'str', 0x468ff0: 'root', 0x401cf0: 'itemidx', 0x5b6b60: 'classidx',
          0x618240: 'attidx', 0x416490: 'attpos', 0x424680: 'equip', 0x5d6010: 'setclass', 0x539b00: 'group',
          0x651b70: 'slot', 0x530d30: 'usable', 0x4176f0: 'get', 0x4ed2a0: 'set', 0x539660: 'va', 0x5bf5e0: 'error',
          0x6303e0: 'objecterror', 0x5420d0: 'drop'}
ROOT_TAG = 0x77000000
state = {}          # per-case model
events = []
strings = {}        # pointer -> text of the case's strings
stopped = []


def cstr(pointer):
    out = bytearray()
    while True:
        b = image.read(pointer + len(out), 1)
        if b == b'\0':
            return out.decode('latin1')
        out += b


def intern(text):
    pointer = image.alloc(len(text) + 1)
    image.write(pointer, text.encode('latin1') + b'\0')
    strings[pointer] = text
    return pointer


def s32(value):
    return value - (1 << 32) if value & 0x80000000 else value


def va(sp):
    fmt = cstr(image.r32(sp + 4))
    out, arg, i = '', 2, 0
    while i < len(fmt):
        if fmt[i] == '%':
            kind = fmt[i + 1]
            value = image.r32(sp + 4 * arg)
            out += cstr(value) if kind == 's' else str(s32(value))
            arg += 1
            i += 2
        else:
            out += fmt[i]
            i += 1
    return intern(out)


def hook(uc, address, size, unused):
    kind = HOOKED.get(address)
    if kind is None:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    arg = lambda n: image.r32(sp + 4 + 4 * n)
    result = 0
    if kind == 'int':
        events.append(['int', s32(arg(1))])
        result = state['params'][str(s32(arg(1)))] & 0xffffffff
    elif kind == 'str':
        events.append(['str', s32(arg(1))])
        result = intern(state['params'][str(s32(arg(1)))])
    elif kind == 'root':
        cls = s32(arg(2))
        events.append(['root', cls])
        image.w32(arg(0), ROOT_TAG | (cls & 0xffffff))
        image.w32(arg(0) + 4, 0)
    elif kind == 'itemidx':
        result = state['items'].get(strings[arg(0)].lower(), -1) & 0xffffffff
    elif kind == 'classidx':
        result = state['classNames'].get(strings[arg(0)].lower(), -1) & 0xffffffff
    elif kind == 'attidx':
        result = state['attachments'].get(strings[arg(0)].lower(), 30) & 0xffffffff
    elif kind == 'attpos':
        result = state['attpos'].get(f'{s32(arg(0))},{s32(arg(1))}', -1) & 0xffffffff
    elif kind == 'group':
        result = state['groups'].get(str(s32(arg(0))), -1) & 0xffffffff
    elif kind == 'slot':
        result = state['slots'].get(str(s32(arg(0))), -1) & 0xffffffff
    elif kind == 'usable':
        result = 1 if state['usable'].get(str(s32(arg(0))), False) else 0
    elif kind == 'get':
        assert image.r32(arg(0)) == ROOT_TAG | (s32(arg(1)) & 0xffffff), 'root handed back to 004176f0'
        events.append(['get', s32(arg(1)), s32(arg(2))])
        result = state['loadout'].get(str(s32(arg(2))), 0) & 0xffffffff
    elif kind == 'set':
        assert image.r32(arg(0)) == ROOT_TAG | (s32(arg(1)) & 0xffffff), 'root handed back to 004ed2a0'
        events.append(['set', s32(arg(1)), s32(arg(2)), s32(arg(3))])
        state['loadout'][str(s32(arg(2)))] = s32(arg(3))
    elif kind == 'equip':
        assert image.r32(arg(0)) == ROOT_TAG | (s32(arg(1)) & 0xffffff), 'root handed back to 00424680'
        events.append(['equip', s32(arg(1)), s32(arg(2)), s32(arg(3))])
    elif kind == 'setclass':
        assert image.r32(arg(0)) == ROOT_TAG | (s32(arg(1)) & 0xffffff), 'root handed back to 005d6010'
        events.append(['setclass', s32(arg(1)), s32(arg(2)), strings[arg(3)]])
    elif kind == 'va':
        result = va(sp)
    elif kind in ('error', 'objecterror', 'drop'):
        if kind == 'drop':
            events.append(['drop', (arg(0) - clients) // CLIENT_SIZE, strings.get(arg(1)) or cstr(arg(1)), s32(arg(2))])
        else:
            message = strings.get(arg(1)) or cstr(arg(1))
            events.append([kind, message])
        uc.reg_write(UC_X86_REG_EIP, SENTINEL)      # the longjmp: the thread ends at the error
        uc.emu_stop()
        stopped.append(kind)
        return
    uc.reg_write(UC_X86_REG_EAX, result)
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)


image.uc.hook_add(UC_HOOK_CODE, hook)
rng = random.Random(0x7a11)

SLOTS = [0, 0, 4, 10, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x1b, 0x1b, 0x1c, 0x20, 0x20, 0x21, 0x25, -1]
GROUPS = [0, 1, 2, 3, 0xe, 0xe, 0x12, 0x12, 0x13, 0x13, 0x0a, 0x14, -1]
LOADOUT_SLOTS = [0, 10, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x1b, 0x1c, 0x20, 0x21, 0x25, 0x26, 0x27, 0x28, 0x29, 0x2a, 0x2b]
CLASSES = [0, 0, 0, 1, 2, 5, 7, 9, 10, 12, -1, 15]
DANGER = ['bonuscard_danger_close', 'BONUSCARD_DANGER_CLOSE', 'BonusCard_Danger_Close']


def universe():
    items, groups, slots, usable = {}, {}, {}, {}
    for index in range(1, 25):
        name = f'item_{index}'
        items[name] = index
        group = rng.choice(GROUPS)
        groups[str(index)] = group
        slots[str(index)] = rng.randrange(0x15, 0x1b) if group == 0xe and rng.randrange(8) else rng.choice(SLOTS)
        usable[str(index)] = rng.randrange(2) == 1
    # an unknown name resolves to -1: group, slot and usability of -1 stay at their defaults
    danger = rng.choice(DANGER)
    items[danger.lower()] = 25
    groups['25'], slots['25'], usable['25'] = 0x12, 0x25, True
    return items, groups, slots, usable, danger


def loadout():
    return {str(s): (0 if rng.randrange(10) < 6 else rng.randrange(1, 26)) for s in LOADOUT_SLOTS}


def run(entry, entnum, params, extra):
    global events
    events = []
    stopped.clear()
    strings.clear()
    state.clear()
    state.update(extra)
    state['params'] = {str(k): v for k, v in params.items()}
    image.call(entry, [entnum])
    return list(events)


def base(cls_param=None):
    items, groups, slots, usable, danger = universe()
    return dict(items={k.lower(): v for k, v in items.items()}, groups=groups, slots=slots, usable=usable, loadout=loadout(),
                classNames={}, attachments={}, attpos={}), items, danger


cases = []

# --- botclassadditem 008245a0 ---
for case in range(700):
    extra, items, danger = base()
    cls = rng.choice(CLASSES)
    pick = rng.randrange(10)
    name = danger if pick == 0 else 'nosuchitem' if pick == 1 else rng.choice([n for n in items if n != danger.lower()])
    before = dict(extra['loadout'])
    out = run(0x8245a0, BOT_SLOT, {0: cls, 1: name}, extra)
    cases.append(dict(method='additem', params={'0': cls, '1': name}, items=extra['items'], groups=extra['groups'],
                      slots=extra['slots'], usable=extra['usable'], loadout=before, events=out,
                      finalLoadout=dict(state['loadout'])))

# --- botclasssetweaponoption 00824900 ---
for case in range(160):
    extra, items, danger = base()
    cls = rng.choice(CLASSES)
    weapon = rng.choice([0, 0, 1, 2, -1])
    option = rng.choice(['camo', 'reticle', 'camo', 'reticle', 'Camo', 'RETICLE', '', 'other', 'reticles', 'camo '])
    value = rng.randrange(-3, 64)
    before = dict(extra['loadout'])
    out = run(0x824900, BOT_SLOT, {0: cls, 1: weapon, 2: option, 3: value}, extra)
    cases.append(dict(method='setweaponoption', params={'0': cls, '1': weapon, '2': option, '3': value}, loadout=before,
                      events=out, finalLoadout=dict(state['loadout'])))

# --- botclassaddattachment 008247f0 ---
for case in range(160):
    extra, items, danger = base()
    cls = rng.choice(CLASSES)
    weapon = rng.choice([n for n in items if n != danger.lower()] + ['nosuchitem'])
    attachment = rng.choice(['reflex', 'acog', 'silencer', 'noattachment', ''])
    slot = rng.choice(['primaryattachment1', 'primaryattachment2', 'secondaryattachment3', 'primary', 'secondary'])
    extra['attachments'] = {'reflex': 1, 'acog': 2, 'silencer': 3}
    extra['attpos'] = {f'{items[w]},{a}': rng.randrange(-1, 5) for w in items for a in (1, 2, 3, 30)}
    before = dict(extra['loadout'])
    out = run(0x8247f0, BOT_SLOT, {0: cls, 1: weapon, 2: attachment, 3: slot}, extra)
    cases.append(dict(method='addattachment', params={'0': cls, '1': weapon, '2': attachment, '3': slot},
                      items=extra['items'], attachments=extra['attachments'], attpos=extra['attpos'], events=out))

# --- botsetdefaultclass 008244a0 ---
class_names = {'class_smg': 10, 'class_cqb': 11, 'class_assault': 12, 'class_lmg': 13, 'class_sniper': 14, 'class_custom_smg': 1}
for case in range(100):
    extra, items, danger = base()
    cls = rng.choice(CLASSES)
    name = rng.choice(list(class_names) + ['nosuchclass', 'CLASS_SMG', 'Class_Assault', ''])
    extra['classNames'] = class_names
    out = run(0x8244a0, BOT_SLOT, {0: cls, 1: name}, extra)
    cases.append(dict(method='setdefaultclass', params={'0': cls, '1': name}, classNames=class_names, events=out))

# --- the prologue (documentation of the retail texts the rig suite checks) ---
prologue = []
for entry, text in ((0x8244a0, 'BotSetDefaultClass'), (0x8245a0, 'BotClassAddItem'), (0x8247f0, 'BotClassAddAttachment'),
                    (0x824900, 'BotClassAddItem'), (0x824a80, 'BotLeaveGame')):
    extra, items, danger = base()
    out = run(entry, HUMAN_SLOT, {0: 0, 1: 'x', 2: 'y', 3: 'z'}, extra)
    assert out == [['error', f"Illegal call to {text}(). Player 'Alice' is not a bot."]], (hex(entry), out)
    prologue.append(dict(entry=hex(entry), events=out))
extra, items, danger = base()
out = run(0x8245a0, 0x10003, {}, extra)
assert out == [['objecterror', 'not an entity']], out
image.w32(ENTITIES + 7 * ENTITY_SIZE + 0x154, 0)
out = run(0x8245a0, 7, {}, extra)
assert out == [['objecterror', 'entity 7 is not a player']], out
extra, items, danger = base()
out = run(0x824a80, BOT_SLOT, {}, extra)
assert out == [['drop', BOT_SLOT, 'EXE_DISCONNECTED', 1]], out
prologue.append(dict(entry='0x824a80', events=out, note='botleavegame on a bot: SV_DropClient(client, "EXE_DISCONNECTED", 1)'))

destination = Path(__file__).with_name('Class') / 'replay.json'
destination.parent.mkdir(exist_ok=True)
destination.write_text(json.dumps(dict(retailSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(), cases=cases,
                                       prologue=prologue), separators=(',', ':')))
print(f'{len(cases)} retail bot class transactions + {len(prologue)} prologue cases -> {destination}')
