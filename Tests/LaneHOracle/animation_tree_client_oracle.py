"""Unchanged client008f07d0 animation-tree entry reservation/order.

The recursive compiler executes unchanged over controlled native object-child
arrays. VM lookup/string and XAnim allocation/connect boundaries are observed
or answered from those arrays; this proves ordering, not ATR tokenization,
animation assets, script connection implementation, or whole-tree acceptance.
"""
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, TEB
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EBX, UC_X86_REG_EDI, UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
objects, children = t.alloc(256), t.alloc(28 * 128)
t.w32(0x2e1a180, objects)
t.w32(0x2e1a280, children)
tls, thread = t.alloc(4), t.alloc(0x2000)
t.w32(TEB + 0x2c, tls)
t.w32(0x343aa74, 0)
t.w32(tls, thread)
names = {10: 'main', 11: 'ordinary', 12: 'additive', 13: 'd', 14: 'a', 15: 'b', 16: 'c'}
strings = {}
for key, name in names.items():
    strings[key] = t.alloc(len(name) + 1)
    t.write(strings[key], name.encode() + b'\0')
root_name = t.alloc(5)
t.write(root_name, b'root\0')
tree = t.alloc(256)
records, child_info, variables = [], {}, {}

def add_object(obj, rows):
    ids = []
    for name, group in rows:
        index = len(child_info) + 1
        child_info[index] = (name, group)
        ids.append(index)
        entry = children + index * 28
        t.write(entry + 0xd, bytes([name & 255]))
        t.write(entry + 0x10, struct.pack('<H', name >> 8))
    t.w32(objects + obj * 8, ids[0] if ids else 0)
    for index, following in zip(ids, ids[1:] + [0]):
        t.w32(children + index * 28 + 0x14, following)

add_object(1, [(10, 2)])
add_object(2, [(11, 3), (12, 4), (13, None)])
add_object(3, [(14, None), (15, None)])
add_object(4, [(16, None)])
for obj, flags in [(2, 0), (3, 0), (4, 0x10)]:
    for key, value in [(0, flags), (1, 1)]:
        pointer = t.alloc(4)
        t.w32(pointer, value)
        variable = 64 + len(variables)
        variables[(obj, key)] = (variable, pointer)

def boundary(uc, address, size, data):
    helpers = {0x458da0, 0x6d0600, 0x6b2cb0, 0x66d060, 0x664260,
               0x63d0e0, 0x4be5b0, 0x8f0740, 0x8f0690}
    if address not in helpers:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    args = [t.r32(sp + 4 + i * 4) for i in range(6)]
    result = 0
    if address == 0x458da0:
        records.append(('blend', args[1], args[3], args[4], args[5]))
    elif address == 0x6d0600:
        records.append(('leaf', args[1]))
    elif address == 0x6b2cb0:
        result = 1 if child_info[args[1]][1] is not None else 2
    elif address == 0x66d060:
        result = child_info[args[1]][1] or 0
    elif address == 0x664260:
        result = variables.get((args[1], args[2]), (0, 0))[0]
    elif address == 0x63d0e0:
        result = next(pointer for variable, pointer in variables.values() if variable == args[1])
    elif address == 0x4be5b0:
        result = strings[args[0]]
    elif address == 0x8f0690:
        records.append(('connect', uc.reg_read(UC_X86_REG_EBX), names[uc.reg_read(UC_X86_REG_EDI)]))
    uc.reg_write(UC_X86_REG_EAX, result)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

t.uc.hook_add(UC_HOOK_CODE, boundary)
expected_connections = [(5, 'a'), (6, 'b'), (2, 'ordinary'), (3, 'd'),
                        (7, 'c'), (4, 'additive'), (1, 'main')]
for fixture in ('ordinary-first', 'additive-first', 'hidden-metadata', 'empty-group', 'markerless-group'):
    records.clear()
    child_info.clear()
    t.write(objects, bytes(256))
    t.write(children, bytes(28 * 128))
    root = [(10, 2)]
    if fixture == 'hidden-metadata':
        root.insert(0, (0x10000, None))
    add_object(1, root)
    add_object(2, [(12, 4), (11, 3), (13, None)] if fixture == 'additive-first'
               else [(11, 3), (12, 4), (13, None)])
    add_object(3, [] if fixture == 'empty-group' else [(14, None), (15, None)])
    add_object(4, [(16, None)])
    saved = variables.pop((3, 1)) if fixture == 'markerless-group' else None
    t.call(0x8f07d0, [0, 1, 0, 0, tree, 1, root_name, 0, 0, 1, 0, 0, 0])
    if saved is not None:
        variables[(3, 1)] = saved
    actual = [row[1:] for row in records if row[0] == 'connect']
    expected = [(2, 'ordinary'), (3, 'd'), (5, 'c'), (4, 'additive'), (1, 'main')] \
        if fixture in ('empty-group', 'markerless-group') else expected_connections
    assert actual == expected, (fixture, records)
    next_index = t.uc.reg_read(UC_X86_REG_EAX)
    assert next_index == (6 if fixture in ('empty-group', 'markerless-group') else 8), (fixture, next_index)
    if fixture == 'markerless-group':
        assert ('leaf', 2) in records and not any(row[0] == 'blend' and row[1] == 2 for row in records)
    assert records[0] == ('blend', 0, 1, 1, 0), (fixture, records)
    assert records[1] == ('blend', 1, 2, 3, 0), (fixture, records)
    print(fixture, 'next-index', next_index, records, 'PASS')

# Execute actual ConnectScriptToAnim008f0690 separately. Instance1 avoids
# the server-only diagnostic name-copy boundary; actual chain patching runs.
for fixture in ('unrequested', 'requested-chain', 'requested-duplicate'):
    t = T6mpImage()
    value, site0, site1, name = [t.alloc(n) for n in (4, 4, 4, 16)]
    t.write(name, b'fixture\0')
    t.w32(value, site0 if fixture == 'requested-chain' else 0)
    t.w32(site0, site1)
    errors = []

    def connect_boundary(uc, address, size, data):
        if address not in (0x4eb3b0, 0x63d0e0, 0x4be5b0, 0x4ecfd0):
            return
        sp = uc.reg_read(UC_X86_REG_ESP)
        if address == 0x4eb3b0:
            result = 0 if fixture == 'unrequested' else 1
        elif address == 0x63d0e0:
            result = value
        elif address == 0x4be5b0:
            result = name
        else:
            errors.append('duplicate')
            result = 0
        uc.reg_write(UC_X86_REG_EAX, result)
        uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)

    t.uc.hook_add(UC_HOOK_CODE, connect_boundary)
    t.call(0x8f0690, [7, 1, 3], regs={'esi': 1, 'eax': 2, 'edi': 10})
    assert errors == (['duplicate'] if fixture == 'requested-duplicate' else []), (fixture, errors)
    if fixture == 'requested-chain':
        assert t.r32(site0) == 0x30007 and t.r32(site1) == 0x30007
        assert t.r32(value) == 0
    elif fixture == 'unrequested':
        assert t.r32(site0) == site1 and t.r32(site1) == 0
    print(fixture, 'chain', hex(t.r32(site0)), hex(t.r32(site1)), 'errors', errors, 'PASS')
