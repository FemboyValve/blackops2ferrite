"""Execute unchanged paired Zombie exposed Start and retain full-record hashes."""
import hashlib
import json
import os
import pathlib
import sys

root = pathlib.Path(__file__).resolve().parents[1]
image = pathlib.Path('E:/GhidraProj/ida-t6zm/t6zm.exe')
digest = hashlib.sha256(image.read_bytes()).hexdigest()
assert digest == '293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce'
os.environ['T6MP_EXE'] = str(image)
sys.path.insert(0, str(root / 'Tests/ViewOracle'))
from t6mp_image import T6mpImage

oracle = T6mpImage()
actor = oracle.alloc(0x2720)
cases = []
for scripted in (0, 1):
    oracle.write(actor, bytes((i * 17 + 3) & 255 for i in range(0x2720)))
    oracle.w32(actor + 0x198, scripted)
    oracle.w32(actor + 0x40, 2)
    oracle.w32(0x233d218, 1234)
    before = oracle.read(actor, 0x2720)
    oracle.call(0x586660, regs={'ecx': actor})
    after = oracle.read(actor, 0x2720)
    cases.append(dict(scripted=scripted, recordSha256=hashlib.sha256(after).hexdigest(),
                      changedOffsets=[i for i in range(len(after)) if before[i] != after[i]]))
report = dict(image=str(image), sha256=digest, unchangedRoutineExecuted=True,
              hooks=[], start='00586660', substate='0057ddd0', levelTime=1234,
              stateDepth=2, fullActorRecordSize=0x2720, cases=cases,
              gameplayAcceptance=False)
output = root.parents[1] / 'build/t6-transit-next/actor-lifecycle/start-oracle.json'
output.write_text(json.dumps(report, indent=2))
print(json.dumps(report, indent=2))
