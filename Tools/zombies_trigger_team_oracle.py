"""Execute authenticated ZM triggerignoreteam and its independent use-list filter."""
import hashlib
import json
import os
import pathlib
import struct
import sys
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
ent = oracle.alloc(0x31c)

# Only the host VM entity-reference boundary is supplied. Neither the method
# nor the consumer machine code is patched, and no parameters are fabricated.
def entity_reference(uc, address, size, user):
    sp = uc.reg_read(UC_X86_REG_ESP)
    uc.reg_write(UC_X86_REG_EAX, ent)
    uc.reg_write(UC_X86_REG_EIP, oracle.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

hook = oracle.uc.hook_add(UC_HOOK_CODE, entity_reference, begin=0x61ed00, end=0x61ed00)
for address, value in [(0x24bb5ca, 1), (0x24bb5cc, 2), (0x24bb5d0, 3)]:
    oracle.write(address, struct.pack('<H', value))
accepted = []
for classname in (1, 2, 3):
    before = bytearray((i * 17 + 9) & 255 for i in range(0x31c))
    before[0x176:0x178] = struct.pack('<H', classname)
    before[0x23e] = 0
    oracle.write(ent, before)
    oracle.call(0x84a8b0, [0, 0])
    before[0x23e] = 1
    assert oracle.read(ent, 0x31c) == before
    accepted.append(classname)
oracle.uc.hook_del(hook)

# Real register calling convention: entity in eax, requested team in edx.
cases = []
for ignore in (0, 1):
    for excluded in (0, 1):
        for team in (0, 1, 2, 9, 255):
            for requested in (0, 1, 2, 9):
                oracle.write(ent + 0x23e, bytes([ignore, excluded]))
                oracle.write(ent + 0x173, bytes([team]))
                result = oracle.call(0x86b840, regs={'eax': ent, 'edx': requested}) & 255
                expected = 0 if ignore else int(team == 255 or
                    (team == requested if excluded else team != requested))
                assert result == expected
                cases.append([ignore, excluded, team, requested, result])
output = root.parents[1] / 'build/t6-transit-next/trigger-team/oracle.json'
output.write_text(json.dumps(dict(image=str(image), sha256=digest,
    method='0084a8b0', canonicalMethod='0084bd80', allowedClasses=accepted,
    onlyEntityReferenceBoundaryHooked=True, fullRecordMutationOnly='23e=1',
    consumer='0086b840', consumerCodeUnchanged=True, consumerCases=cases,
    gameplayAcceptance=False), indent=2))
print(f'{output}: 3 full-record setter cases and {len(cases)} unchanged consumer cases passed')
