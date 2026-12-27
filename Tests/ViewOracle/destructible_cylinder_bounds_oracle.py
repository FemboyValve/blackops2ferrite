"""Complete unchanged t6mp gjk_cylinder_t::calc_aabb 00477110.
Paired from server0073b780 by a unique 64-byte relocation-masked instruction signature.
No hooks or patched instructions; exact source endpoint-sphere bounds, not tessellation.
"""
import hashlib, json, math, random, struct
from pathlib import Path
from t6mp_image import T6mpImage, T6MP

f = lambda v: struct.unpack('<f', struct.pack('<f', v))[0]
bits = lambda v: struct.unpack('<I', struct.pack('<f', v))[0]
t = T6mpImage(); cylinder=t.alloc(0xa0); matrix=t.alloc(64); lo=t.alloc(12); hi=t.alloc(12)
t.write(matrix, struct.pack('<16f',1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1))
rng=random.Random(0x477110); cases=[]; failures=[]
for index in range(72):
    angle=f(rng.uniform(-math.pi, math.pi)); c=f(math.cos(angle)); s=f(math.sin(angle))
    rows=[[c,s,0],[-s,c,0],[0,0,1]]
    origin=[f(rng.uniform(-150,150))for _ in range(3)]
    height=f(rng.uniform(.01,50)); radius=f(rng.uniform(.01,20))
    t.write(cylinder, bytes(0xa0)); t.w32(cylinder+0x50,0); t.wf(cylinder+0x54,height,radius,0)
    for row,values in enumerate(rows):t.wf(cylinder+0x60+row*16,*values,0)
    t.wf(cylinder+0x90,*origin,1)
    t.call(0x477110,[matrix,lo,hi],regs={'ecx':cylinder})
    minimum=struct.unpack('<3f',t.read(lo,12));maximum=struct.unpack('<3f',t.read(hi,12))
    first=[f(origin[k]+f(height*rows[0][k]))for k in range(3)]
    second=[f(origin[k]-f(height*rows[0][k]))for k in range(3)]
    predicted_lo=[min(f(first[k]-radius),f(second[k]-radius))for k in range(3)]
    predicted_hi=[max(f(first[k]+radius),f(second[k]+radius))for k in range(3)]
    if list(map(bits,minimum))!=list(map(bits,predicted_lo))or list(map(bits,maximum))!=list(map(bits,predicted_hi)):failures.append(index)
    cases.append(dict(rows=[[bits(v)for v in row]for row in rows],origin=list(map(bits,origin)),halfHeight=bits(height),radius=bits(radius),minimum=list(map(bits,minimum)),maximum=list(map(bits,maximum))))
path=Path(__file__).parent/'Data/destructible_cylinder_bounds.json'
path.write_text(json.dumps(dict(imageSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),entry='00477110',completeBody=True,hooks=[],cases=cases),indent=2))
print(f'{len(cases)} complete unchanged client cylinder-bound transactions; mirrored capture mismatches={len(failures)}')
if failures:raise AssertionError(failures[:8])
