"""Execute unchanged t6mp CG_DestructibleRewindToTime (005d0920).

Observes genuine FX_KillEffectHandle and CG_DestructibleUpdateDObj CALL
boundaries; does not substitute their rendering/FX resource owners. In
particular client piece FX is +8, unlike the reading edition's +4.
"""
import hashlib
import json
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP, UC_X86_REG_EAX

PIN = '7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752'
assert hashlib.sha256(open(T6MP, 'rb').read()).hexdigest() == PIN
t = T6mpImage()
inst, ddef, pieces, states, centities = (t.alloc(n) for n in (0x70, 0x80, 0x138 * 32, 0x18 * 32, 0x380 * 4))
t.w32(inst, 2)
t.w32(inst + 4, states)
t.w32(inst + 0x14, ddef)
t.w32(ddef + 0x10, pieces)
t.w32(0x1140878, centities)
calls = []

def hook(uc, address, size, user):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x5d09ea:  # actual dedicated dvar guard; typed bool boundary
        uc.reg_write(UC_X86_REG_EAX, 0)
        uc.reg_write(UC_X86_REG_EIP, address + 5)
    elif address in (0x5d0ae7, 0x5d0b18):
        target = 0x4fd010 if address == 0x5d0ae7 else 0x455f40
        raw = t.read(address, 5)
        assert raw[0] == 0xe8 and address + 5 + int.from_bytes(raw[1:], 'little', signed=True) == target
        argc = 3 if address == 0x5d0ae7 else 1
        args = [t.r32(sp + i * 4) for i in range(argc)]
        calls.append({'target': f'{target:08x}', 'args': args})
        uc.reg_write(UC_X86_REG_EIP, address + 5)

t.uc.hook_add(UC_HOOK_CODE, hook)

def packed(codes):
    value = sum(code << (i * 3) for i, code in enumerate(codes))
    return [(value >> (i * 32)) & 0xffffffff for i in range(3)]

cases = []
health = [100 + i * 17 for i in range(32)]
fractions = [.9, .7, .5, .3, .1]
for i, amount in enumerate(health):
    t.w32(pieces + i * 0x138 + 0x110, amount)
    for s, fraction in enumerate(fractions):
        t.wf(pieces + i * 0x138 + s * 48 + 4, fraction)

def run(name, history, time, codes=None, burned=False, count=32):
    calls.clear()
    t.w32(ddef + 0xc, count)
    t.write(inst + 0x1c, bytes(0x50))
    rows = []
    for i, (stamp, stage_codes) in enumerate(history):
        words = packed(stage_codes)
        rows.append({'time': stamp, 'words': words})
        for j, word in enumerate(words): t.w32(inst + 0x1c + i * 16 + j * 4, word)
        t.w32(inst + 0x28 + i * 16, stamp)
    t.w32(centities + 2 * 0x380 + 0x1e4, 8 if burned else 0)
    for i in range(count):
        t.write(states + i * 24, struct.pack('<h', 1234))
        t.w32(states + i * 24 + 4, 0xaaaaaaaa)  # proves client +4 is NOT killed
        t.w32(states + i * 24 + 8, 1000 + i if i % 2 == 0 else 0)
    t.call(0x5d0920, [0, inst, time])
    output = [struct.unpack('<h', t.read(states + i * 24, 2))[0] for i in range(count)]
    if codes is None:
        assert output == [1234] * count and not calls
    else:
        expected = []
        for i, stage in enumerate(codes[:count]):
            if burned or stage == 5: expected.append(-1)
            elif stage == 0: expected.append(health[i])
            else:
                product = struct.unpack('<f', struct.pack('<f', health[i] * struct.unpack('<f', struct.pack('<f', fractions[stage - 1]))[0]))[0]
                expected.append(int(product) - 1)
        assert output == expected, (name, output, expected)
        assert calls[-1] == {'target': '00455f40', 'args': [centities + 2 * 0x380]}
        expected_kills = [{'target': '004fd010', 'args': [0, 1000+i, 1]} for i in range(count) if burned and i % 2 == 0]
        assert calls[:-1] == expected_kills
    cases.append({'name': name, 'history': rows, 'time': time, 'burned': burned, 'count': count,
                  'health': health[:count], 'breakFractions': fractions, 'output': output,
                  'fxKills': [x['args'][1] for x in calls if x['target'] == '004fd010'],
                  'updateDObj': bool(calls and calls[-1]['target'] == '00455f40')})

a = [i % 6 for i in range(32)]
b = [(i + 2) % 6 for i in range(32)]
run('empty history', [], 500)
run('zero sentinel excluded', [(0, a)], 500)
run('equal time excluded', [(500, a)], 500)
run('future excluded', [(501, a)], 500)
run('negative nonzero time admitted', [(-10, a)], 0, a)
run('initial all full', [(1, [0]*32)], 500, [0]*32)
run('all stages across bit word boundaries', [(100, a)], 101, a)
run('last eligible slot rather than maximum timestamp', [(400, a), (200, b)], 500, b)
run('ineligible trailing slot preserves choice', [(100, a), (600, b)], 500, a)
run('fifth history slot wins', [(1, a), (2, a), (3, a), (4, a), (5, b)], 6, b)
run('burn override selective genuine client FX handles', [(1, a)], 500, a, True)
run('selected empty definition still updates DObj', [(1, a)], 500, [], count=0)
out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), 'Data', 'destructible_rewind_client.json')
os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
with open(out, 'w', encoding='utf-8') as f:
    json.dump({'imageSHA256': PIN, 'function': '005d0920', 'cases': cases}, f, indent=2)
print(f'unchanged destructible rewind: {len(cases)} cases PASS; FX kill and DObj publication observed boundaries')
