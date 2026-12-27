"""Execute the retail bot weapon-selection write path of t6mp.exe under Unicorn only; never launch the game or reference rebuild.

python weapon_oracle.py runs, from the image E:\\GudStuff\\t6mp.exe (override: T6MP_EXE):

  * G_SelectWeapon 0067d510(clientNum, weapon): the reliable "%c %i" server command, then the bot store at 0067d54c.
  * Bot_SetWeapon 006858b0(clientNum, weapon): the unconditional level.bots[clientNum].weapon (+0x4dc) store.
  * Player_SwitchToWeapon 00822410(ent, immediate): bot path (0082245a: store, result 1, no server command) and the
    human path (immediate clears ps.weapon +0x1b8, G_SelectWeapon with ps.clientNum +0x1a0).
  * the setspawnweapon tail 00822eb3..00822ed3: G_SelectWeapon(clientNum, weapon) then the bot store again.

SV_IsBot 00607480 and G_SelectWeapon itself run for real (they read client_t +0x4028c through svs.clients 0291c0c0 and
level.bots 02366bb4). What is intercepted and answered from the case model: the script parameter reads (0054e990), the
weapon-name lookup (006f80f0) and VerifyWeaponIndex (00553060), BG_PlayerHasWeapon (004420e0), the format helper (00539660),
SV_GameSendServerCommand (006b2920) and Scr_AddInt (00523b50): all logged in call order. Each case asserts the retail
effect (record words, server-command log, result) against the stated semantics, and every transaction's ordered trace of
stateful steps (SV_IsBot test, server command, BG_PlayerHasWeapon, ps.weapon clear, record store, Scr_AddInt) is written to
Weapon/replay.json. The WeaponTests target in ../tests.buildscript replays those traces against the production T6BotWeaponSelection (the same
control flow the game's G_SelectWeapon / Player_SwitchToWeapon / setspawnweapon run), so the managed port is paired to the
retail routines, not only to hand-written assertions.
"""
import hashlib
import json
from pathlib import Path
import random
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP, SENTINEL
from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

ENTITIES, ENTITY_SIZE, CLIENTS_PTR, CLIENT_SIZE = 0x21ef7c0, 0x31c, 0x291c0c0, 0x4e180
BOTS_PTR, BOT_SIZE, WEAPON = 0x2366bb4, 0x510, 0x4dc
CLIENT_PS_WEAPON, CLIENT_PS_CLIENTNUM, TEST_CLIENT = 0x1b8, 0x1a0, 0x4028c
SLOTS, SELECT_FORMAT, SELECT_CHAR = 8, 0xc3a9e8, 0x68

image = T6mpImage()
clients = image.alloc(CLIENT_SIZE * SLOTS)
gclients = image.alloc(0x6000 * SLOTS)
bots = image.alloc(BOT_SIZE * SLOTS)
image.w32(CLIENTS_PTR, clients)
image.w32(BOTS_PTR, bots)
for n in range(SLOTS):
    ent = ENTITIES + n * ENTITY_SIZE
    image.w32(ent, n)
    image.w32(ent + 0x154, gclients + n * 0x6000)
    image.w32(gclients + n * 0x6000 + CLIENT_PS_CLIENTNUM, n)

HOOKED = {0x54e990: 'str', 0x6f80f0: 'weaponidx', 0x553060: 'verify', 0x4420e0: 'has', 0x539660: 'va', 0x6b2920: 'send',
          0x523b50: 'addint'}
state, events, trace = {}, [], []


def s32(value):
    return value - (1 << 32) if value & 0x80000000 else value


def hook(uc, address, size, unused):
    sp = uc.reg_read(UC_X86_REG_ESP)
    arg = lambda n: image.r32(sp + 4 + 4 * n)
    if address == 0x607480:                      # SV_IsBot runs for real; the trace notes the test
        trace.append(f'isbot|{s32(arg(0))}')
        return
    kind = HOOKED.get(address)
    if kind is None:
        return
    result = 0
    if kind == 'str':
        result = 0x1000
    elif kind == 'weaponidx':
        result = state['weapon']
    elif kind == 'verify':
        events.append(['verify', arg(0)])
    elif kind == 'has':
        events.append(['has', arg(1)])
        trace.append(f'has|{arg(1)}')
        result = (gclients + state['slot'] * 0x6000 + 0x10) if state['has'] else 0
    elif kind == 'va':
        events.append(['va', arg(0), arg(1), arg(2)])
        state['lastva'] = arg(2)
        result = 0x2000
    elif kind == 'send':
        events.append(['send', s32(arg(0)), s32(arg(1))])
        trace.append(f'send|{s32(arg(0))}|{state["lastva"]}')
    elif kind == 'addint':
        events.append(['addint', s32(arg(0)), s32(arg(1))])
        trace.append(f'ret|{s32(arg(1))}')
    uc.reg_write(UC_X86_REG_EAX, result)
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)


def written(uc, access, address, size, value, unused):
    for base, stride, offset, label in ((bots, BOT_SIZE, WEAPON, 'store'), (gclients, 0x6000, CLIENT_PS_WEAPON, 'clearps')):
        if base <= address < base + stride * SLOTS and (address - base) % stride == offset:
            slot = (address - base) // stride
            trace.append(f'store|{slot}|{value & 0xffffffff}' if label == 'store' else f'clearps|{slot}')


image.uc.hook_add(UC_HOOK_CODE, hook)
image.uc.hook_add(UC_HOOK_MEM_WRITE, written)
rng = random.Random(0x5e1ec7)
JUNK = 0xdeadbeef
checks, cases = 0, []


def check(condition, text):
    global checks
    checks += 1
    if not condition:
        raise AssertionError(text)


def reset(bot_slots):
    image.write(clients, b'\0' * (CLIENT_SIZE * SLOTS))
    for n in range(SLOTS):
        image.w32(bots + n * BOT_SIZE + WEAPON, JUNK)
        image.w32(gclients + n * 0x6000 + CLIENT_PS_WEAPON, 0x11110000 + n)
        image.w32(clients + n * CLIENT_SIZE + TEST_CLIENT, 1 if n in bot_slots else 0)
    events.clear()
    trace.clear()


def weapon_words():
    return [image.r32(bots + n * BOT_SIZE + WEAPON) for n in range(SLOTS)]


def expect_words(slot, weapon):
    words = [JUNK] * SLOTS
    if slot is not None:
        words[slot] = weapon
    return words


def select_command(slot, weapon):
    return [['va', SELECT_FORMAT, SELECT_CHAR, weapon], ['send', slot, 1]]


for _ in range(64):
    bot_slots = {n for n in range(SLOTS) if rng.randrange(3) == 0}
    slot, weapon = rng.randrange(SLOTS), rng.randrange(1, 0x100) | (rng.randrange(0, 0x40) << 8)
    is_bot = slot in bot_slots

    # --- G_SelectWeapon 0067d510: the command for everyone, the store only for a test client ---
    reset(bot_slots)
    image.call(0x67d510, [slot, weapon])
    check(weapon_words() == expect_words(slot if is_bot else None, weapon), f'G_SelectWeapon bot={is_bot}: record words')
    check(events == select_command(slot, weapon), 'G_SelectWeapon: server command')
    cases.append(dict(routine='select', slot=slot, bots=sorted(bot_slots), weapon=weapon, trace=list(trace)))

    # --- Bot_SetWeapon 006858b0: unconditional store, nothing else ---
    reset(bot_slots)
    image.call(0x6858b0, [slot, weapon])
    check(weapon_words() == expect_words(slot, weapon) and events == [], 'Bot_SetWeapon: store only, no checks')
    check(trace == [f'store|{slot}|{weapon}'], 'Bot_SetWeapon: one store, no SV_IsBot test')

    # --- Player_SwitchToWeapon 00822410 (switchtoweapon immediate=0, switchtoweaponimmediate immediate=1) ---
    for immediate in (0, 1):
        for has in (False, True):
            reset(bot_slots)
            state.update(slot=slot, weapon=weapon, has=has)
            image.call(0x822410, [ENTITIES + slot * ENTITY_SIZE, immediate])
            ps_weapon = image.r32(gclients + slot * 0x6000 + CLIENT_PS_WEAPON)
            results = [e for e in events if e[0] == 'addint']
            sent = [e for e in events if e[0] == 'send']
            check(len(results) == 1 and results[0][2] == (1 if has else 0), f'switch result bot={is_bot} has={has}')
            if is_bot:
                check(weapon_words() == expect_words(slot if has else None, weapon), 'switch(bot): record')
                check(sent == [] and ps_weapon == 0x11110000 + slot, 'switch(bot): no server command, ps.weapon untouched')
            elif has:
                check(weapon_words() == expect_words(None, 0), 'switch(human): record untouched')
                check(sent == [['send', slot, 1]], 'switch(human): G_SelectWeapon command to ps.clientNum')
                check(ps_weapon == (0 if immediate else 0x11110000 + slot), 'switch(human): immediate clears ps.weapon')
            else:
                check(sent == [] and weapon_words() == expect_words(None, 0) and ps_weapon == 0x11110000 + slot,
                      'switch(human, no weapon): nothing')
            cases.append(dict(routine='switch', slot=slot, bots=sorted(bot_slots), weapon=weapon, has=has, immediate=bool(immediate),
                              trace=list(trace)))

    # --- setspawnweapon tail 00822eb3: G_SelectWeapon, then the bot store again (same value) ---
    reset(bot_slots)
    image.call(0x822eb3, [0, 0, SENTINEL], regs={'ebx': slot, 'edi': weapon})
    check(weapon_words() == expect_words(slot if is_bot else None, weapon), 'setspawnweapon tail: record words')
    check(events == select_command(slot, weapon), 'setspawnweapon tail: one server command')
    cases.append(dict(routine='spawntail', slot=slot, bots=sorted(bot_slots), weapon=weapon, trace=list(trace)))

destination = Path(__file__).with_name('Weapon') / 'replay.json'
destination.parent.mkdir(exist_ok=True)
destination.write_text(json.dumps(dict(retailSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(), cases=cases), separators=(',', ':')))
print(f'weapon oracle: {checks} checks passed over {len(cases) + 64} transactions (t6mp.exe retail routines under Unicorn); '
      f'{len(cases)} traced transactions -> {destination}')
