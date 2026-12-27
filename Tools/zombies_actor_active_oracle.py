"""Execute SP_actor's plain bound-record initializer from paired ZM bytes.

Stops before AI animation selection/linking; this is record parity, not spawning.
The only host hooks are CRT memset/atexit, and a stop at the verified boundary.
"""
import hashlib
import json
import os
import pathlib
import struct
import sys

root = pathlib.Path(__file__).resolve().parents[1]
exe = pathlib.Path('E:/GhidraProj/ida-t6zm/t6zm.exe')
digest = hashlib.sha256(exe.read_bytes()).hexdigest()
assert digest == '293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce'
os.environ['T6MP_EXE'] = str(exe)
sys.path.insert(0, str(root / 'Tests/ViewOracle'))
from t6mp_image import T6mpImage, SENTINEL
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EAX, UC_X86_REG_EIP

image = T6mpImage()
actor = image.alloc(0x2720)
entity = image.alloc(0x31c)
sentient = image.alloc(0x8c)
image.w32(0x233caac, actor)
image.w32(0x233d218, 1250)
path_dvar = image.fake_dvar(6, 0)
image.w32(path_dvar + 0x18, 15)
image.w32(0x233c92c, path_dvar)
image.w32(0x231f770, image.fake_dvar(6, 0))
image.w32(entity, 123)
image.w32(entity + 0x304, 7)
image.wf(entity + 0x134, 12, 34, 56)
image.wf(entity + 0x140, 0, 0, 0)
image.write(sentient, struct.pack('<I', entity))

def hosted(uc, address, size, user):
    if address == 0x612815:
        uc.reg_write(UC_X86_REG_EIP, SENTINEL)
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0xa6cb60:
        target, value, length = struct.unpack('<III', image.read(sp + 4, 12))
        image.write(target, bytes([value & 255]) * length)
        uc.reg_write(UC_X86_REG_EAX, target)
    elif address == 0xa6efad:
        uc.reg_write(UC_X86_REG_EAX, 0)  # register process-exit destructor
    else:
        return
    uc.reg_write(UC_X86_REG_ESP, sp + 4)
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))

for address in (0xa6cb60, 0xa6efad, 0x612815):
    image.uc.hook_add(UC_HOOK_CODE, hosted, begin=address, end=address)
assert image.call(0x4eabc0) == actor
# Enter only after real allocator/sentient services, at the exact normal binding
# branch. Stack matches the three preserved registers and the sentient local.
image.call(0x612436, [0, 0, SENTINEL, sentient, 0],
    regs=dict(esi=actor, edi=entity, eax=sentient, ebx=0))
snapshot = bytearray(image.read(actor, 0x2720))
for offset in (4, 8, 0x1cb0):
    snapshot[offset:offset + 4] = bytes(4)  # typed owners replace image pointers
words = [(i, struct.unpack_from('<I', snapshot, i)[0]) for i in range(0, len(snapshot), 4)
    if snapshot[i:i + 4] != bytes(4)]
generated = root / 'Source/BlackOps2CSharp/Server/T6ZombiesActorActiveOracle.g.cs'
generated.write_text('\n'.join(['// Captured from unchanged paired ZM SP_actor plain initializer.',
    'namespace T6.Game;', 'internal static class T6ZombiesActorActiveOracle', '{',
    '    internal static readonly (int Offset, uint Value)[] Words = [',
    *[f'        (0x{o:x}, 0x{v:08x}u),' for o, v in words], '    ];', '}', '']))
report = root.parents[1] / 'build/t6-transit-next/actor/active-record-oracle.json'
report.write_text(json.dumps(dict(image=str(exe), sha256=digest, start='00612436',
    stop='00612815', hostServices=['CRT memset', 'CRT atexit'],
    typedPointerExclusions=[4, 8, 0x1cb0], entityNumber=123, useCount=7,
    origin=[12, 34, 56], angles=[0, 0, 0], pathRandomPercent=15, threatInterval=0,
    snapshotSha256=hashlib.sha256(snapshot).hexdigest(), words=words,
    actorSpawnExecuted=False), indent=2))
print(report)
