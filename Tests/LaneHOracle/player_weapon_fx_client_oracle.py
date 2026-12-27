"""Execute unchanged t6mp CG_AddPlayerWeaponFx00479e30.

The recovered server-source label is 004be790; that address is NOT the
client routine. The client entry is traced from CG_AddViewWeapon0059b3f0
through CG_AddPlayerWeapon0062b780's final call at0062bcf5.
Only definition/policy queries and external effect emission calls are
controlled at their actual CALL instructions. No image bytes are replaced.
This proves draw admission, dispatch order and transient flag consumption,
not authored effects, pose resolution, collision, rendering or live play.
"""
import os, sys, struct
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EAX, UC_X86_REG_EIP

t = T6mpImage()
cg, ps, snap, cent, definition = [t.alloc(n) for n in (0x70000, 0x3000, 0x3000, 0x400, 0xa00)]
t.w32(0x113f18c, cg)
# Controlled interned tag identities, not replacements for native instructions.
for address, tag in [(0x24e5680, 101), (0x24e5684, 102), (0x24e568c, 103),
                     (0x24e5676, 104), (0x24e5678, 105)]:
    t.write(address, struct.pack('<H', tag))

state = {}
events = []

def boundary(uc, address, size, _):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address in (0x479e78, 0x479ed7):
        assert t.r32(sp) == state['weapon']
        uc.reg_write(UC_X86_REG_EAX, definition)
    elif address == 0x479e86:
        uc.reg_write(UC_X86_REG_EAX, state.get('fire_type', 0))
    elif address in (0x479f90, 0x47a05f):
        uc.reg_write(UC_X86_REG_EAX, state.get('dual', False))
    elif address == 0x479ec2:
        events.append(('charge', t.r32(sp + 4)))
        uc.reg_write(UC_X86_REG_EAX, state.get('charge_weapon', state['weapon']))
    elif address == 0x47a049:
        assert [t.r32(sp + n) for n in (0, 4, 8)] == [0, cg, cent]
        events.append(('touch',))
    elif address in (0x479fd1, 0x47a017, 0x47a082, 0x47a0c9):
        args = tuple(t.r32(sp + n * 4) for n in range(5))
        assert args[0] == 0 and args[2] == state['weapon']
        events.append(('flash', args[1], args[3], args[4]))
    elif address in (0x479f3d, 0x479f65):
        args = tuple(t.r32(sp + n * 4) for n in range(4))
        assert args[:3] == (0, 0x700, state['weapon'])
        events.append(('cooldown', args[3]))
    elif address in (0x47a0fd, 0x47a131):
        args = tuple(t.r32(sp + n * 4) for n in range(6))
        assert args[:3] == (0, cent + 0x1dc, 7)
        events.append(('brass', args[3], args[4], args[5]))
    else:
        return
    assert t.read(address, 1) == b'\xe8', hex(address)
    uc.reg_write(UC_X86_REG_EIP, address + 5)

t.uc.hook_add(UC_HOOK_CODE, boundary)

cases = [
    dict(name='hidden draw clears transient bits', flags=0xff, draw=False, expected=[]),
    dict(name='hidden local world lane', flags=0xff, view=False, other=2, expected=[]),
    dict(name='right view flash and brass', flags=0x34,
         expected=[('flash', 0x700, 1, 101), ('brass', 104, 0, 1)], counters=(1, 0)),
    dict(name='coalesced dual view firing', flags=0x6c, dual=True, right=6, left=0x28,
         expected=[('flash', 0x700, 1, 101), ('flash', 0x700, 1, 102),
                   ('brass', 104, 0, 0), ('brass', 105, 1, 0)], counters=(1, 1)),
    dict(name='dual view state suppresses flashes', flags=0x0c, dual=True, right=0, left=0,
         expected=[], counters=(1, 1)),
    dict(name='dual view interrupted right flag', flags=4, dual=True, right=0x32, left=0,
         expected=[('flash', 0x700, 1, 101)], counters=(1, 0)),
    dict(name='world alternate tag and left ordering', flags=0x0c, view=False, dual=True, alt=True,
         expected=[('touch',), ('flash', 5, 0, 102), ('flash', 5, 0, 103)]),
    dict(name='world left requires dual', flags=8, view=False,
         expected=[('touch',)]),
    dict(name='cooldown strict greater counts', flags=0, right=0, threshold=3, initial=(4, 3),
         expected=[('cooldown', 101)]),
    dict(name='firing state retains cooldown counts', flags=0, right=6, threshold=3, initial=(4, 5),
         expected=[], counters=(4, 5)),
    dict(name='third person admits local world', flags=4, view=False, other=2, third=1,
         expected=[('touch',), ('flash', 5, 0, 101)]),
    dict(name='charged null selection preserves flags', flags=0x34, fire_type=8, charge=2,
         charge_weapon=0, expected=[('charge', 2)], final=0x34),
]

for case in cases:
    state.clear(); state.update(case); state['weapon'] = 7
    events.clear()
    for ptr, length in ((cg, 0x70000), (ps, 0x3000), (snap, 0x3000),
                        (cent, 0x400), (definition, 0xa00)):
        t.write(ptr, bytes(length))
    t.w32(cg + 0x28, snap); t.w32(cg + 0x480a0, case.get('third', 0))
    t.w32(snap + 0x28, case.get('other', 0)); t.w32(snap + 0x1b0, 5)
    t.w32(cent + 0x1dc, 5); t.w32(cent + 0x2c0, 7)
    t.w32(cent + 0x378, case['flags'])
    t.w32(ps + 0x1d0, case.get('right', 6)); t.w32(ps + 0x1d4, case.get('left', 6))
    t.w32(ps + 0x4ec, case.get('charge', 0))
    t.w32(definition + 0x78, case.get('threshold', 0))
    t.write(definition + 0x635, bytes([case.get('alt', False)]))
    initial = case.get('initial', (0, 0))
    t.w32(cg + 0x695ec, initial[0]); t.w32(cg + 0x695f0, initial[1])
    t.call(0x479e30, [0, ps, cent, 7, int(case.get('view', True)), int(case.get('draw', True))])
    assert events == case['expected'], (case['name'], events, case['expected'])
    expected_flags = case.get('final', case['flags'] & 0xffffff83)
    assert t.r32(cent + 0x378) == expected_flags, case['name']
    assert (t.r32(cg + 0x695ec), t.r32(cg + 0x695f0)) == case.get('counters', (0, 0)), case['name']
    print(case['name'], 'PASS')
print('unchanged client player weapon FX draw policy: 12 boundary fixtures PASS; effect rendering untested')
