"""Execute unchanged MP trigger_radius, initializer and sentient policy.

Only external script/spawn input getters, script/drop errors and world linking
are intercepted. Float returns execute an x87 FLD/RET trampoline, matching the
actual Scr_GetFloat ABI. Every successful complete entity image is compared.
"""
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

t = T6mpImage()
entity, spawn, scalar, trampoline = [t.alloc(n) for n in (0x31c, 16, 4, 16)]
t.write(trampoline, b'\xd9\x05' + struct.pack('<I', scalar) + b'\xc3')
inputs = {}
links = []
argc = 5
requests = []

class SourceError(Exception): pass

def ret(uc, value=None):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if value is not None: uc.reg_write(UC_X86_REG_EAX, value)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

def cstring(address):
    value = bytearray()
    while t.read(address, 1) != b'\0':
        value += t.read(address, 1)
        address += 1
    return value.decode('ascii')

def boundary(uc, address, size, data):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x6bc560:
        ret(uc, argc)
    elif address == 0x581e50:
        index = t.r32(sp + 8)
        requests.append(index)
        t.wf(scalar, inputs[index])
        uc.reg_write(UC_X86_REG_EIP, trampoline)
    elif address == 0x49f2c0:
        key = cstring(t.r32(sp + 8))
        out = t.r32(sp + 16)
        t.wf(out, inputs.get(key, 0.0))
        ret(uc, int(key in inputs))
    elif address in (0x5bf5e0, 0x4ecfd0):
        raise SourceError(cstring(t.r32(sp + 8)))
    elif address == 0x4090a0:
        links.append(t.r32(sp + 4))
        ret(uc)

t.uc.hook_add(UC_HOOK_CODE, boundary)

def execute(flags, radius, height, map_wait=None, mapped=False):
    global inputs
    radius, height = float(radius), float(height)
    inputs = {'radius': radius, 'height': height} if mapped else {3: radius, 4: height}
    if map_wait is not None: inputs['wait'] = map_wait
    before = bytearray([0xa5] * 0x31c)
    struct.pack_into('<i', before, 0x184, flags)
    expected = bytearray(before)
    struct.pack_into('<6f', expected, 0x100, -radius, -radius, 0, radius, radius, height)
    contents = (0 if flags & 8 else 0x40000000) | 0x200000
    for flag, bit in ((1,0x40000),(2,0x80000),(4,0x100000),(16,8)):
        if flags & flag: contents |= bit
    struct.pack_into('<I', expected, 0x118, contents)
    struct.pack_into('<I', expected, 0x238, 1023)
    struct.pack_into('<I', expected, 0xa0, 0)
    struct.pack_into('<H', expected, 0xde, 1023)
    for offset, value in ((0xfa,0x21),(0x172,4),(0x23c,63),(0xf6,255)):
        expected[offset] = value
    if mapped and map_wait is not None and map_wait <= 0:
        struct.pack_into('<I', expected, 0x184, (flags | 64) & 0xffffffff)
    t.write(entity, before)
    links.clear(); requests.clear()
    t.call(0x666c10, [entity, spawn if mapped else 0])
    assert links == [entity]
    assert requests == ([] if mapped else [3, 4])
    assert t.read(entity, 0x31c) == expected, (flags, radius, height, map_wait, mapped)

for flags, radius, height in ((0,15,8),(1,24.5,96),(2,128,64),(4,0,0),
                              (8,-3,7),(16,32,-4),(31,17.25,91),(-1,40,80)):
    execute(flags, radius, height)
for wait in (None, 1, 0, -1, float('nan'), float('inf'), -float('inf')):
    execute(0, 15, 8, wait, mapped=True)
for argc in (0, 3, 4):
    inputs = {3:15,4:8}; links.clear()
    try: t.call(0x666c10, [entity, 0])
    except SourceError as e:
        assert str(e) == 'USAGE: spawn( "trigger_radius", <origin>, <spawnflags>, <radius>, <height> )'
    else: raise AssertionError('missing argument count accepted')
    assert not links
for missing in ('radius', 'height'):
    inputs = {'radius':15,'height':8}
    del inputs[missing]
    links.clear()
    try: t.call(0x666c10, [entity, spawn])
    except SourceError as e:
        assert str(e) == missing + ' not specified for trigger_radius at (%g %g %g)'
    else: raise AssertionError('missing map dimension accepted')
    assert not links
print('unchanged client: 15 complete radius spawn images, exact float argument order, three usage and two map errors PASS')
