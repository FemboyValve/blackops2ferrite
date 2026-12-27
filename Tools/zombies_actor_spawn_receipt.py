"""Record the actual paired ZM actor spawn and field-copy contract."""
import hashlib
import json
import pathlib
import re
import struct
import pefile
import os
import sys

root = pathlib.Path(__file__).resolve().parents[1]
image = pathlib.Path('E:/GhidraProj/ida-t6zm/t6zm.exe')
digest = hashlib.sha256(image.read_bytes()).hexdigest()
assert digest == '293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce'
pe = pefile.PE(str(image))
def read(address, size):
    return pe.get_data(address - pe.OPTIONAL_HEADER.ImageBase, size)
source = (root / 'Source/BlackOps2CSharp/Server/GameFields.g.cs').read_text()
block = source.split('EntityFields =', 1)[1].split('];', 1)[0]
entries = re.findall(r'new\("([^"]+)", \[([^\]]+)\]\)', block)
fields = []
for index, (name, text) in enumerate(entries):
    native = struct.unpack('<5I', read(0xc6d1a0 + index * 20, 20))
    words = [int(value.strip(), 16) for value in text.split(',')]
    native_name = read(native[0], 100).split(b'\0', 1)[0].decode('ascii')
    assert native_name == name
    assert list(native[1:4]) == words[:3]
    fields.append(dict(name=name, offset=words[0], size=words[1], type=words[2]))
assert len(fields) == 15
# Execute the unchanged copy routine. String slots are null in this isolated
# copy test, so the real Scr_SetString owner also executes without host hooks.
os.environ['T6MP_EXE'] = str(image)
sys.path.insert(0, str(root / 'Tests/ViewOracle'))
from t6mp_image import T6mpImage
oracle = T6mpImage()
src = oracle.alloc(0x31c)
dst = oracle.alloc(0x31c)
source_bytes = bytearray((i * 31 + 7) & 255 for i in range(0x31c))
destination_bytes = bytearray((i * 11 + 19) & 255 for i in range(0x31c))
for field in fields:
    if field['type'] == 5:
        source_bytes[field['offset']:field['offset'] + 2] = bytes(2)
        destination_bytes[field['offset']:field['offset'] + 2] = bytes(2)
oracle.write(src, source_bytes)
oracle.write(dst, destination_bytes)
oracle.call(0x475840, [dst, src])
copied = oracle.read(dst, 0x31c)
expected = bytearray(destination_bytes)
for field in fields:
    offset = field['offset']
    size = {0: 4, 3: 4, 5: 2, 6: 12, 17: 2}.get(field['type'], 0)
    expected[offset:offset + size] = source_bytes[offset:offset + size]
assert copied == expected, 'Actual field copy changed bytes outside authenticated table'
report = dict(image=str(image), sha256=digest, fieldCopy=dict(address='00475840',
    table='00c6d1a0', fields=fields, scriptCopy='006a2f90',
    unchangedRoutineExecuted=True, fullRecordSha256=hashlib.sha256(copied).hexdigest(),
    allOutsideTableBytesPreserved=True),
    spawnActor=dict(address='006861d0', arguments=['spawner', 'targetname',
        'skipVisibilityCheck', 'getEnemyInfo', 'updateSightAndThreat'],
        bytesSha256=hashlib.sha256(read(0x6861d0, 0x24b)).hexdigest()),
    finishAll=dict(address='0051d460', authoredTypeOrder=True,
        precacheArgument='per-type byte index starting at 1', spawnerEntityThreads=True,
        bytesSha256=hashlib.sha256(read(0x51d460, 0x1ed)).hexdigest()),
    dropToFloor=dict(address='00575ef0', startOffsetZ=1, endOffsetZ=-128,
        mins=[-15, -15, 0], maxs=[15, 15, 30], mask='02820011'),
    gameplayAcceptance=False)
output = root.parents[1] / 'build/t6-transit-next/actor/spawn-receipt.json'
output.write_text(json.dumps(report, indent=2))
print(output)
