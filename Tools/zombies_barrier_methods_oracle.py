"""Execute authenticated retail barrier flag methods over all byte values.

Only VM integer input/output boundaries are hooked. Entity/type validation,
piece addressing, and actual mutation instructions execute unchanged.
"""
import hashlib, json, os, pathlib, struct, sys
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

root = pathlib.Path(__file__).resolve().parents[1]
image = pathlib.Path('E:/GhidraProj/ida-t6zm/t6zm.exe')
digest = hashlib.sha256(image.read_bytes()).hexdigest()
assert digest == '293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce'
os.environ['T6MP_EXE'] = str(image)
sys.path.insert(0, str(root / 'Tests/ViewOracle'))
from t6mp_image import T6mpImage
oracle = T6mpImage()
ent = 0x21c56c0 + 0x31c * 37
owner, definition = oracle.alloc(64), oracle.alloc(560)
oracle.w32(0x2346670 + 4, owner)
oracle.w32(owner + 4, definition)
oracle.w32(definition + 52, 6)
get_int = 0x858876 + 5 + struct.unpack('<i', oracle.read(0x858877, 4))[0]
add_int = 0x858335 + 5 + struct.unpack('<i', oracle.read(0x858336, 4))[0]
piece = 0
result = None
def boundary(uc, address, size, userdata):
    global result
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == get_int:
        assert oracle.r32(sp + 4) == 0 and oracle.r32(sp + 8) == 0
        uc.reg_write(UC_X86_REG_EAX, piece)
    elif address == add_int:
        result = oracle.r32(sp + 8)
    else:
        return
    uc.reg_write(UC_X86_REG_ESP, sp + 4)
    uc.reg_write(UC_X86_REG_EIP, oracle.r32(sp))
oracle.uc.hook_add(UC_HOOK_CODE, boundary)
methods = [(0x858820, 0xff, 8), (0x8588d0, 0xf7, 0),
           (0x858980, 0xfc, 0), (0x858a30, 0xfc, 1),
           (0x858ae0, 0xff, 0x10), (0x858b90, 0xfc, 2)]
checks = 0
for address, mask, bits in methods:
    for piece in range(6):
        for value in range(256):
            record = bytearray((i * 29 + 3) & 255 for i in range(0x31c))
            struct.pack_into('<H', record, 0xd8, 20)
            struct.pack_into('<I', record, 0x54, 1)
            record[0x58 + piece * 2] = value
            oracle.write(ent, record)
            oracle.call(address, [37])
            expected = bytearray(record)
            expected[0x58 + piece * 2] = (value & mask) | bits
            assert oracle.read(ent, 0x31c) == expected
            checks += 1
# Counts must stay integer-valued even though IDA names the callee Scr_AddBool.
for count in range(7):
    oracle.w32(definition + 52, count)
    oracle.call(0x8582d0, [37])
    assert result == count
    checks += 1
report = dict(image=str(image), sha256=digest, unchangedRetailMethodsExecuted=True,
              hooks=['Scr_GetInt input', 'Scr_AddBool integer output'],
              fullEntityRecordCompared=True, checks=checks,
              addresses=[f'{a:08x}' for a, _, _ in methods], gameplayAcceptance=False)
output = root.parents[1] / 'build/t6-transit-next/barrier-methods/oracle.json'
output.write_text(json.dumps(report, indent=2))
print(output)
