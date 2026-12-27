"""Complete unchanged client00422b70; zero hooks/patches,272 source IDs."""
import json
import sys
from t6mp_image import T6mpImage

t = T6mpImage()
cases = []
for name, ids, queries in [
    ('empty', [0]*272, [0,1,-1,12345]),
    ('last-slot', [0]*271+[12345], [0,12345,12346]),
    ('full', list(range(1,273)), [0,1,272,273]),
    ('signed', [-7]+list(range(1,272)), [-7,0,271,272]),
]:
    for slot, value in enumerate(ids): t.w32(0x2e52594+slot*0x1c, value)
    for query in queries:
        result = t.call(0x422b70, [query]) & 0xff
        assert result == int(query in ids)
        cases.append(dict(Name=name, Query=query, Result=result))
if len(sys.argv)>1:
    with open(sys.argv[1], 'w', encoding='utf-8') as f:
        json.dump(dict(Source='00422b70',Builtin='007bf510',Hooks=0,Patches=0,Cases=cases), f, indent=2)
        f.write('\n')
print('unchanged paired client soundplaying:15 transactions passed; hooks=0 patches=0')
