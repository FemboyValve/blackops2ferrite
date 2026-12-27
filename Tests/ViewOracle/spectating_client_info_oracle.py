"""Unchanged t6mp 009794c0 with explicit Lua/client-name transport boundaries.

Getter instructions, unsigned admission, bgs team read and field ordering run
unchanged. External Lua table writes and name/clan lookup are recorded boundary
values; I_CleanStr 00583e70 is also executed unchanged without callee hooks.
"""
import json, os, struct, sys
sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
cg, vm = t.alloc(0x74000), t.alloc(0x80)
t.w32(0x113f18c, cg)
t.w32(0x3271530, vm)
records, rows = [], []
name, clan = b'Spectator', b'[TAG]'

def ret(uc, value=0):
    sp = uc.reg_read(UC_X86_REG_ESP)
    uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

def cstring(p):
    return t.read(p, 128).split(b'\0', 1)[0].decode('ascii')

def hook(uc, address, size, user):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x42efe0:
        records.append(['controller', t.r32(sp + 4)])
        ret(uc, 0)
    elif address == 0x702310:
        records.append(['table', t.r32(sp + 4), t.r32(sp + 8), t.r32(sp + 12)])
        ret(uc)
    elif address == 0x6d39d0:
        records.append(['int', cstring(t.r32(sp + 4)), t.r32(sp + 8), t.r32(sp + 12)])
        ret(uc)
    elif address == 0x66afa0:
        records.append(['string', cstring(t.r32(sp + 4)), cstring(t.r32(sp + 8)), t.r32(sp + 12)])
        ret(uc)
    elif address in (0x55d8e0, 0x6fb320):
        records.append(['name-boundary' if address == 0x55d8e0 else 'clan-boundary',
                        t.r32(sp + 4), t.r32(sp + 8), t.r32(sp + 16)])
        if address == 0x55d8e0:
            records[-1].append(t.r32(sp + 20))
        t.write(t.r32(sp + 12), (name if address == 0x55d8e0 else clan) + b'\0')
        ret(uc, 1)

t.uc.hook_add(UC_HOOK_CODE, hook)
for client in (-1, 0, 17, 18):
    t.w32(cg + 0x48248, client & 0xffffffff)
    if 0 <= client < 18:
        t.w32(cg + 0x69a8c + client * 0x808, 9)
    records.clear()
    result = t.call(0x9794c0, [vm])
    expected = ['controller', 'table'] if client < 0 or client >= 18 else [
        'controller', 'table', 'int', 'name-boundary', 'string', 'clan-boundary', 'string', 'int', 'int']
    assert result == 1 and [r[0] for r in records] == expected
    if 0 <= client < 18:
        assert [r[1] for r in records if r[0] in ('int', 'string')] == [
            'clientNum', 'name', 'clanTag', 'teamID', 'playerClientNum']
    rows.append(dict(client=client, result=result, records=list(records)))

clean_rows = []
for raw in (b'^1^2A^9B', b'^^1A', b'\x01A\xffB', b'x' * 36 + b'^', b'plain'):
    storage = t.alloc(len(raw) + 1)
    t.write(storage, raw + b'\0')
    t.call(0x583e70, [storage])
    clean_rows.append(dict(before=raw.hex(), after=t.read(storage, len(raw) + 1).split(b'\0', 1)[0].hex()))

if len(sys.argv) > 1:
    with open(sys.argv[1], 'w') as output:
        json.dump(dict(getter=rows, clean=clean_rows), output, indent=2)
print('unchanged spectator getter: 4 complete boundary transactions; unchanged cleaner: 5 transactions PASS')
