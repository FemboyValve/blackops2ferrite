"""LUI bomb timer oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python bomb_timer_oracle.py [out.g.cs] [case-count]
Writes Source/BlackOps2CSharp/Client/T6BombTimerOracle.g.cs, replayed by the HUD suite `bomb-timer-oracle`
(`BlackOps2CSharpTests hud <install> mp_raid bomb-timer-oracle`).

Runs t6mp's 0098eb40 (LUIElement_BombTimerLayout, the layout setupBombTimer 004d2e40 installs) whole on random cgame /
cgs / nextSnap states, element index bytes and archived match-state words. The image's own code runs for va 00539660
and the CRT's _vsnprintf 00a739ef behind it. Replaced, with what the port's replay sets up the same way:
  * 00635ef0 Sys_GetValue(1) (va's per-thread buffers): a zeroed 0x1004-byte block (four 0x400 buffers + the index);
  * 00a817bc _getptd_noexit (the CRT's per-thread data, behind _LocaleUpdate and _errno): a zeroed _tiddata whose
    ptmbcinfo (+0x68) / ptlocinfo (+0x6c) are the image's static __ptmbcinfo (010530c0) / __ptlocinfo (01053400), the
    "C" locale t6mp starts with;
  * 00623160 LUI_LUIElement_SetText: records the string (the replay compares the port's text bytes);
  * 00630bd0 LUIElement_DefaultLayout: records that it ran with the layout's own arguments (the replay checks the
    port always reaches it);
  * 004ecfd0 Com_Error: a stop (va's overflow error; never reached).
cgArray (0113f18c) / cgsArray (0113f168) are NULL or point at blocks; cg.nextSnap (+0x28) is NULL or a snapshot whose
words +0x23b08 .. +0x23b7c (archivedState.bombTimer[0..1] and the rest of the 128-byte MatchState after it) are the
row's words. The index byte stays within the MatchState image (0..29), the bytes the port's snapshot model carries.
"""
import os, random, struct, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Client',
                                                         'T6BombTimerOracle.g.cs')
CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 600

LAYOUT = 0x0098eb40
WORDS = 30                      # snapshot +0x23b08 .. +0x23b7f: MatchState +8 .. +0x7f
image = T6mpImage()
u = image.uc
CG = image.alloc(0x100)
CGS = image.alloc(0x100)
SNAP = image.alloc(0x24000)
ELEMENT = image.alloc(0x200)
VA_TLS = image.alloc(0x1004)
PTD = image.alloc(0x214)
ROOT, LCN, GAME_DT, REAL_DT, LSTATE = 0x13572468, 0, 50, 33, 0x2468ace0

state = {}


def ret(uc, value=None):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if value is not None:
        uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)


def arg(uc, n):
    return image.r32(uc.reg_read(UC_X86_REG_ESP) + 4 + 4 * n)


def cstring(address):
    out = bytearray()
    while True:
        c = image.read(address + len(out), 1)[0]
        if c == 0:
            return bytes(out)
        out.append(c)


def hook(uc, address, size, data):
    if address == 0x635ef0:
        assert arg(uc, 0) == 1
        ret(uc, VA_TLS)
    elif address == 0xa817bc:
        ret(uc, PTD)
    elif address == 0x623160:
        assert arg(uc, 0) == ELEMENT and arg(uc, 2) == LSTATE
        assert state['text'] is None
        state['text'] = cstring(arg(uc, 1))
        ret(uc, 0)
    elif address == 0x630bd0:
        assert [arg(uc, i) for i in range(6)] == [LCN, ELEMENT, ROOT, GAME_DT, REAL_DT, LSTATE]
        state['layout'] += 1
        ret(uc, 0)
    elif address == 0x4ecfd0:
        raise RuntimeError('Com_Error reached')


for a in (0x635ef0, 0xa817bc, 0x623160, 0x630bd0, 0x4ecfd0):
    u.hook_add(UC_HOOK_CODE, hook, begin=a, end=a)

r = random.Random(20261011)
cases = []
for n in range(CASES):
    guard = r.random()
    has_cg = 0 if guard < 0.04 else 1
    has_cgs = 0 if 0.04 <= guard < 0.08 else 1
    has_next = 0 if 0.08 <= guard < 0.12 else 1
    index = r.choice([0, 0, 0, 1, 1, 1, r.randrange(0, WORDS)])
    server_time = r.choice([r.randrange(0, 2_000_000), r.randrange(0, 1 << 32), 0x7fffff00, 0x80000010])
    words = [r.getrandbits(32) for _ in range(WORDS)]
    kind = r.random()
    if kind < 0.15:
        target = 0
    elif kind < 0.3:
        target = server_time + r.randrange(-3, 4) * 1000 + r.randrange(-2, 3)   # second boundaries and the sign edge
    elif kind < 0.8:
        target = server_time + r.randrange(-60000, 120000)
    else:
        target = r.getrandbits(32)                                             # wraps of word - serverTime
    words[index] = target & 0xffffffff

    image.write(CG, bytes(0x100))
    image.write(CGS, bytes(0x100))
    image.write(SNAP + 0x23b00, bytes(0x80))
    image.write(VA_TLS, bytes(0x1004))
    image.write(PTD, bytes(0x214))
    image.w32(PTD + 0x68, image.r32(0x10530c0))
    image.w32(PTD + 0x6c, image.r32(0x1053400))
    image.w32(0x113f18c, CG if has_cg else 0)
    image.w32(0x113f168, CGS if has_cgs else 0)
    image.w32(CG + 0x28, SNAP if has_next else 0)
    image.w32(SNAP + 8, server_time)
    for i, w in enumerate(words):
        image.w32(SNAP + 0x23b08 + 4 * i, w)
    image.write(ELEMENT, bytes(0x200))
    image.write(ELEMENT + 0xb8, bytes([index]))
    state['text'] = None
    state['layout'] = 0
    image.call(LAYOUT, [LCN, ELEMENT, ROOT, GAME_DT, REAL_DT, LSTATE])
    assert state['layout'] == 1
    text = state['text']
    assert text is None or len(text) <= 12
    packed = (text or b'').ljust(12, b'\0')
    row = [has_cg, has_cgs, has_next, index, server_time & 0xffffffff] + words
    row += [0 if text is None else 1, len(text or b'')] + list(struct.unpack('<3I', packed))
    cases.append(row)

ROW = len(cases[0])
with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/ViewOracle/bomb_timer_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal static partial class T6BombTimerTests\n{\n')
    f.write('    const int OracleRow = %d;\n\n' % ROW)
    f.write('    static readonly uint[] Oracle =\n    [\n')
    for row in cases:
        f.write('        ' + ' '.join('0x%x,' % (v & 0xffffffff) for v in row) + '\n')
    f.write('    ];\n}\n')
set_rows = [c for c in cases if c[5 + WORDS]]
print('wrote', OUT, len(cases), 'cases (row', ROW, '):', len(cases) - len(set_rows), 'without text,',
      sum(1 for c in set_rows if c[6 + WORDS] == 0), 'empty,', sum(1 for c in set_rows if c[6 + WORDS] > 0), 'formatted,',
      sum(1 for c in set_rows if c[6 + WORDS] > 2), 'wider than 2')
