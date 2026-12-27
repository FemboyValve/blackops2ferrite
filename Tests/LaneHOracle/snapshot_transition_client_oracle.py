"""Original CG_SetNextSnap player transition decision suffix.

Runs unchanged client instructions 006493be (entity-player branch) or 006495bb
(non-entity branch) through 006496a4. Original demo/team predicates and memcpy
execute. Entity reset, respawn, mark detach and client-angle consumers are recorded
at their side-effect boundary; their implementations are outside this fixture.
"""
import os, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, STACK
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import *

t = T6mpImage()
cg = t.alloc(0x90000)
old, new = t.alloc(0x30000), t.alloc(0x30000)
entities = t.alloc(0x380 * 18)
t.w32(0x113f18c, cg)
t.w32(0x1140878, entities)
t.w32(0x2562bc0, t.fake_dvar(6, 0))
sp = STACK - 0x400
events = []

def hook(uc, address, size, _):
    if address == 0x6496a4:
        uc.emu_stop()
    elif address in (0x7d1b00, 0x45c3d0, 0x429300, 0x5a4cb0):
        esp = uc.reg_read(UC_X86_REG_ESP)
        if address == 0x7d1b00:
            events.append(('reset', t.r32(esp + 12), t.r32(esp + 16)))
        elif address == 0x45c3d0:
            events.append(('respawn', t.r32(esp + 8)))
        elif address == 0x5a4cb0:
            events.append(('detach',))
        else:
            events.append(('old-trans-state',))
        uc.reg_write(UC_X86_REG_EIP, t.r32(esp))
        uc.reg_write(UC_X86_REG_ESP, esp + 4)

t.uc.hook_add(UC_HOOK_CODE, hook)

def run(other=2, old_pm=0, new_pm=0, old_stats=1, new_stats=1,
        old_client=0, new_client=0, valid=True, old_flags=0, new_flags=0,
        restart=False, jump=False, demo=False, spectator=False, demo_spectator=False):
    events.clear()
    t.write(cg, bytes(0x90000)); t.write(old, bytes(0x30000)); t.write(new, bytes(0x30000))
    t.write(entities, bytes(0x380 * 18)); t.write(sp, bytes(0x180))
    t.w32(cg + 0x24, old); t.w32(cg + 0x28, new)
    t.w32(cg + 0x48098, restart)
    t.w32(cg + 0x69a8c, 9 if spectator else 1)
    t.w32(0x30f4404, 2 if demo else 0); t.w32(0x30f4408, 4 if demo_spectator else 0)
    for snap, pm, stats, client in ((old, old_pm, old_stats, old_client), (new, new_pm, new_stats, new_client)):
        t.w32(snap + 0x14, pm); t.w32(snap + 0x254, stats); t.w32(snap + 0x1b0, client)
    t.w32(new + 0x28, other)
    ent = entities + new_client * 0x380
    t.w32(ent + 0x160, old_flags); t.w32(ent + 0x1e0, new_flags)
    t.w32(sp + 0x14, cg); t.w32(sp + 0x104, new); t.w32(sp + 0x100, 0)
    t.w32(sp + 0x24, jump)
    t.w32(sp + 0x34, 0x80000000 >> old_client)
    for register, value in ((UC_X86_REG_ESP, sp), (UC_X86_REG_ESI, ent if other & 6 else cg),
                            (UC_X86_REG_EDI, new_client), (UC_X86_REG_EBP, 1 if valid else 0),
                            (UC_X86_REG_EBX, 0)):
        t.uc.reg_write(register, value)
    if not other & 6: t.uc.reg_write(UC_X86_REG_EBP, new)
    t.uc.emu_start(0x6493be if other & 6 else 0x6495bb, 0x6496a4, count=100000)
    assert t.uc.reg_read(UC_X86_REG_EIP) == 0x6496a4
    return bool(t.read(cg + 0x80b4c, 1)[0]), tuple(events), t.r32(old + 0x254)

cases = [
    ('ordinary', {}, (False, (), 1)),
    ('absent local entity', {'valid':False}, (True, (('reset',1,0),),1)),
    ('lerp teleport', {'new_flags':2}, (True,(('reset',0,0),),1)),
    ('unrelated entity flag', {'new_flags':4}, (False,(),1)),
    ('map restart', {'restart':True}, (True,(('reset',1,0),('respawn',0),('detach',)),1)),
    ('respawn counter', {'new_stats':2}, (True,(('reset',1,0),('respawn',1),('detach',)),2)),
    ('demo ignores counter', {'new_stats':2,'demo':True}, (False,(),1)),
    ('demo counter fourteen', {'new_stats':14,'demo':True}, (True,(('reset',1,0),('respawn',1),('detach',)),14)),
    ('client changes', {'new_client':1}, (True,(('reset',1,0),('respawn',1),('old-trans-state',),('detach',)),1)),
    ('demo jump', {'jump':True}, (True,(('reset',1,0),('respawn',1),('detach',)),1)),
    ('spectator leaves pm ten', {'spectator':True,'old_pm':10}, (True,(('reset',1,0),('respawn',1),('detach',)),1)),
    ('playing team leaves pm ten', {'old_pm':10}, (False,(),1)),
    ('demo spectator leaves pm ten', {'demo':True,'demo_spectator':True,'old_pm':10}, (True,(('reset',1,0),('respawn',1),('detach',)),1)),
    ('non entity ordinary', {'other':0}, (False,(),1)),
    ('non entity pm five entry', {'other':0,'new_pm':5}, (True,(('reset',1,0),),1)),
    ('non entity pm five retained', {'other':0,'new_pm':5,'old_pm':5}, (False,(('reset',1,0),),1)),
    ('non entity respawn', {'other':0,'new_stats':2}, (False,(('respawn',1),),2)),
    ('non entity restart', {'other':0,'restart':True}, (False,(('respawn',0),),1)),
]
for name, arguments, expected in cases:
    actual = run(**arguments)
    assert actual == expected, (name,actual,expected)
    print('original006493be/006495bb',name,actual,'PASS')
print('18 original snapshot transition decision groups PASS')
