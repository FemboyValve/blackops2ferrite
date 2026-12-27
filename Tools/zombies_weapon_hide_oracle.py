"""Execute unchanged ZM tag merge and unique selection, with real variant layout."""
import hashlib, itertools, json, os, pathlib, struct, sys
root = pathlib.Path(__file__).resolve().parents[1]
image = pathlib.Path('E:/GhidraProj/ida-t6zm/t6zm.exe')
digest = hashlib.sha256(image.read_bytes()).hexdigest()
assert digest == '293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce'
os.environ['T6MP_EXE'] = str(image)
sys.path.insert(0, str(root / 'Tests/ViewOracle'))
from t6mp_image import T6mpImage
o = T6mpImage()
def ptr(a, v): o.write(a, struct.pack('<I', v))
def tags(values):
    a = o.alloc(64)
    o.write(a, struct.pack('<32H', *(values + [0] * (32-len(values)))))
    return a
variant, attachments, uniques = o.alloc(0x200), o.alloc(256), o.alloc(380)
ptr(0x3243478 + 4, variant)
ptr(variant + 24, attachments)
ptr(variant + 28, uniques)
ptr(attachments, 1)
base = [10, 20, 30, 40]
unique_tags = [[10, 20, 50], [10, 30, 60, 70], [10, 40, 70, 80]]
uptrs = [o.alloc(64) for _ in unique_tags]
for p, t in zip(uptrs, unique_tags): ptr(p+36, tags(t))
ptr(variant + 36, tags(base))
for i, p in enumerate(uptrs): ptr(uniques+i*4, p)
ptr(uniques+12, 0) # field three is deliberately NULL
out, selected = o.alloc(64), o.alloc(12)
cases = []
for fields in itertools.product(range(4), repeat=3):
    weapon = 1 | fields[0]<<8 | fields[1]<<14 | fields[2]<<20
    o.call(0x45ca90, [weapon, selected])
    actual_ptrs = struct.unpack('<3I', o.read(selected, 12))
    selection = [uptrs.index(p) if p else -1 for p in actual_ptrs]
    o.write(out, bytes(64))
    o.call(0x4d85f0, [weapon, out])
    actual_tags = list(struct.unpack('<32H', o.read(out, 64)))
    if 0 in actual_tags: actual_tags = actual_tags[:actual_tags.index(0)]
    active = []
    for i in selection:
        if i == -1: break
        active.append(unique_tags[i])
    expected = [t for t in base if all(t in a for a in active)]
    for a in active:
        for t in a:
            if t not in base and t not in expected: expected.append(t)
    assert actual_tags == expected, (fields, actual_tags, expected)
    cases.append(dict(weapon=weapon, selected=selection, tags=actual_tags))
# Fast branch, bypassed if either first attachment or first unique is NULL.
for offset in (attachments, uniques):
    old = o.r32(offset); ptr(offset, 0)
    o.write(out, bytes(64)); o.call(0x4d85f0, [1 | 1<<8, out])
    assert list(struct.unpack('<5H', o.read(out, 10))) == base + [0]
    ptr(offset, old)
ptr(variant+36, tags([10, 10, 20]))
ptr(uptrs[1]+36, tags([10]))
o.write(out, bytes(64)); o.call(0x4d85f0, [1 | 1<<8, out])
assert struct.unpack('<2H', o.read(out, 4)) == (10, 0)
duplicateBaseCases = 1
dest = root.parents[1] / 'build/t6-transit-next/weapon-hide/oracle.json'
dest.write_text(json.dumps(dict(image=str(image), sha256=digest, noHooks=True,
    selection='0045ca90', merge='004d85f0', variantAccessor='0064e3b0',
    cases=cases, fastBranchCases=2, duplicateBaseCases=duplicateBaseCases, gameplayAcceptance=False), indent=2))
cs = ['namespace T6.Game;', 'internal static class T6WeaponHideOracle', '{',
    '    internal static readonly (uint Weapon, int[] Selected, ushort[] Tags)[] Cases =', '    [']
for c in cases:
    cs.append('        (%du, [%s], [%s]),' % (c['weapon'], ', '.join(map(str,c['selected'])), ', '.join(map(str,c['tags']))))
cs += ['    ];', '}']
(root/'Source/BlackOps2CSharp/Server/T6WeaponHideOracle.g.cs').write_text('\n'.join(cs)+'\n')
print(f'{dest}: 64 unchanged selection+merge cases and 2 fast branches passed')
