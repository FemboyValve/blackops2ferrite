"""Authenticate actual t6mp0084c8d0 obituary selector and event writes.

The selector instructions execute unchanged. Only script argument access,
weapon lookup and temporary-entity allocation boundaries return controlled
fixture values. This proves selector/field semantics, not VM, allocation,
snapshot admission, client kill-feed formatting or whole-game acceptance.
"""
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

WEAPON = 0x12345678
# MOD, impact type, weapon type, attacker argument type, eventParm, weaponModel
CASES = [
    (0, 0, 0, 1, WEAPON, 1),
    (7, 0, 0, 1, 7, 0),
    (7, 0, 8, 1, WEAPON, 1),
    (16, 0, 0, 1, 16, 0),
    (16, 15, 0, 1, WEAPON, 1),
    (9, 0, 0, 1, 9, 0),
    (13, 0, 0, 1, 13, 0),
    (12, 0, 0, 1, 12, 0),
    (10, 0, 0, 1, 10, 0),
    (14, 0, 0, 1, WEAPON, 1),
    (0, 0, 0, 0, WEAPON, 1),
]

t = T6mpImage()
victim, attacker, definition, event = [t.alloc(0x400) for _ in range(4)]
t.write(victim, b'\x03\x00')
t.write(attacker, b'\x04\x00')

for mod, impact, weapon_type, attacker_type, expected_parm, expected_model in CASES:
    t.write(event, bytes(0x400))
    t.w32(definition + 0x28, impact)
    t.w32(definition + 0x1c, weapon_type)
    spawned = []

    def boundary(uc, address, size, data):
        sp = uc.reg_read(UC_X86_REG_ESP)
        returns = {
            0x54e990: 0,  # Scr_GetString argument 2
            0x6f80f0: WEAPON,  # BG_GetWeaponForFullName boundary
            0x5846f0: definition,  # weapon definition accessor
            0x59dd70: mod,  # G_MeansOfDeathFromScriptParam
            0x6d63a0: attacker_type,  # Scr_GetType argument 1
            0x4a2450: 0x14,  # Scr_GetPointerType: entity
        }
        if address == 0x443170:  # Scr_GetEntity
            result = victim if t.r32(sp + 4) == 0 else attacker
        elif address == 0x6e8150:  # G_TempEntity: capture source event ID
            spawned.append((t.rf(t.r32(sp + 4), 3), t.r32(sp + 8)))
            result = event
        elif address in returns:
            result = returns[address]
        else:
            return
        uc.reg_write(UC_X86_REG_EAX, result)
        uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)

    hook = t.uc.hook_add(UC_HOOK_CODE, boundary)
    try:
        t.call(0x84c8d0)
    finally:
        t.uc.hook_del(hook)
    assert spawned == [([0.0, 0.0, 0.0], 0x76)], spawned
    assert t.r32(event + 0xd4) == expected_parm
    assert t.read(event + 0xf5, 1)[0] == expected_model
    assert t.read(event + 0xfa, 1)[0] == 8  # broadcast
    assert int.from_bytes(t.read(event + 0xde, 2), 'little') == 3
    expected_attacker = 4 if attacker_type == 1 else 0x3fe
    assert int.from_bytes(t.read(event + 0xe0, 2), 'little') == expected_attacker
    print('actual0084c8d0', 'MOD=', mod, 'impact=', impact,
          'weaponType=', weapon_type, 'eventParm=%08x' % expected_parm,
          'weaponModel=', expected_model, 'attacker=', expected_attacker, 'PASS')
print('obituary selector native fixtures: 11 PASS (unchanged selector instructions)')
