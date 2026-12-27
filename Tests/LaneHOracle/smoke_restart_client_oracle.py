"""Unchanged paired-client CG_RestartSmokeGrenades, 004b88c0.

Only real external worker/FX pool/weapon-def CALL boundaries are observed.
ByteToDir and the SIMD forward-axis constructor execute from retail bytes.
The resulting axis bits are an oracle, not recomputed with managed equations.
"""
import json
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
cg, cgs, snap, weapon = t.alloc(0x90000), t.alloc(0x3000), t.alloc(0x4000), t.alloc(0x800)
t.w32(0x113f18c, cg)
t.w32(0x113f168, cgs)
t.w32(cg + 0x28, snap)
t.w32(cg + 0x4808c, 5000)
t.w32(weapon + 0x6f0, 0x12345678)
calls = []
boundaries = {0x4b88cc: 0x42aed0, 0x4b88fb: 0x470da0,
              0x4b8911: 0x414990, 0x4b89aa: 0x5846f0, 0x4b89dd: 0x64a830}

def hook(uc, address, size, user):
    if address not in boundaries:
        return
    raw = t.read(address, 5)
    assert raw[0] == 0xe8
    assert address + 5 + int.from_bytes(raw[1:], 'little', signed=True) == boundaries[address]
    sp = uc.reg_read(UC_X86_REG_ESP)
    target = boundaries[address]
    if target == 0x42aed0:
        calls.append({'kind': 'wait', 'local': t.r32(sp)})
    elif target == 0x470da0:
        calls.append({'kind': 'kill', 'local': t.r32(sp), 'effect': t.r32(sp + 4)})
    elif target == 0x414990:
        calls.append({'kind': 'rewind', 'local': t.r32(sp), 'time': t.r32(sp + 4)})
    elif target == 0x5846f0:
        calls.append({'kind': 'weapon', 'weapon': t.r32(sp)})
        uc.reg_write(UC_X86_REG_EAX, weapon)
    else:
        origin, axis = t.r32(sp + 12), t.r32(sp + 16)
        calls.append({'kind': 'play', 'local': t.r32(sp), 'effect': t.r32(sp + 4),
                      'time': t.r32(sp + 8), 'origin': list(struct.unpack('<3I', t.read(origin, 12))),
                      'axis': list(struct.unpack('<9I', t.read(axis, 36)))})
    uc.reg_write(UC_X86_REG_EIP, address + 5)

t.uc.hook_add(UC_HOOK_CODE, hook)
fixtures = []
def fixture(name, direction=0, flags=0x4000, launch=4900, expiry=5100, kind=0, sequence=1,
            effects=(0x12345678,), has_snapshot=True, count=1):
    t.write(cgs + 0xddc, bytes(40 * 4))
    for i, effect in enumerate(effects): t.w32(cgs + 0xddc + i * 4, effect)
    t.write(snap, bytes(0x4000))
    t.w32(cg + 0x28, snap if has_snapshot else 0)
    t.w32(snap + 0x2a18, count)
    entity = snap + 0x2a24
    t.w32(entity + 4, flags)
    t.wf(entity + 24, 10, 20, 30)
    t.w32(entity + 84, launch)
    t.w32(entity + 128, expiry)
    t.write(entity + 216, struct.pack('<H', kind))
    t.w32(entity + 228, 7)
    t.write(entity + 240, struct.pack('<h', sequence))
    t.w32(entity + 196 + ((sequence - 1) & 3) * 4, direction)
    calls.clear()
    t.call(0x4b88c0, [0])
    fixtures.append({'name': name, 'direction': direction, 'flags': flags, 'launch': launch,
                     'expiry': expiry, 'type': kind, 'sequence': sequence, 'effects': list(effects),
                     'hasSnapshot': has_snapshot, 'count': count, 'calls': list(calls)})

fixture('ordinary')
fixture('nonaxis-direction', direction=4)
fixture('invalid-direction', direction=162)
fixture('event-ring-wrap', direction=78, sequence=-1)
fixture('inclusive-launch-and-expiry', launch=5000, expiry=5000)
fixture('no-smoke-flag', flags=0)
fixture('future-launch', launch=5001)
fixture('expired', expiry=4999)
fixture('wrong-entity-type', kind=1)
fixture('null-snapshot', has_snapshot=False)
fixture('empty-snapshot', count=0)
fixture('all-slots-and-definition-filter', effects=(0x87654321, 0x12345678, 0x87654321))
for case in fixtures:
    assert case['calls'][0]['kind'] == 'wait'
    assert [c['effect'] for c in case['calls'] if c['kind'] == 'kill'] == case['effects']
    assert [c for c in case['calls'] if c['kind'] == 'rewind'] == [{'kind': 'rewind', 'local': 0, 'time': 5000}]
    eligible = case['hasSnapshot'] and case['count'] and case['flags'] & 0x4000 and case['launch'] <= 5000 <= case['expiry'] and case['type'] == 0
    assert len([c for c in case['calls'] if c['kind'] == 'play']) == (1 if eligible else 0)
out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), 'Data', 'smoke_restart_client.json')
os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
with open(out, 'w', encoding='utf-8') as f: json.dump(fixtures, f, indent=2)
print(f'unchanged smoke restart: {len(fixtures)} cases; real ByteToDir and SIMD axis bytes; output={out}')
