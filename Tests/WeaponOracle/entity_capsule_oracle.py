"""Execute isolated t6mp CM_TraceCapsuleThroughCapsule 00885810 and nested native helpers.
No game process, no substituted geometry math, no intercepted nested helper calls.
"""
import sys, os, json, gzip, random, struct, hashlib
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP
image=T6mpImage(); rng=random.Random(885810)
f=lambda x:struct.unpack('<f',struct.pack('<f',x))[0]
b=lambda x:struct.unpack('<I',struct.pack('<f',x))[0]
vec=lambda lo,hi:[f(rng.uniform(lo,hi)) for _ in range(3)]
n=int(sys.argv[2]) if len(sys.argv)>2 else 1200
cases=[]
for i in range(n):
    image.reset_heap(); tw=image.alloc(0xf0); model=image.alloc(0x30); brush=image.alloc(0x30); trace=image.alloc(0x40)
    size=[f(rng.choice([0,2,4,15,20])),f(rng.choice([0,2,4,15,20])),f(rng.choice([0,4,10,30,36,40]))]
    # Include points, spheres, upright capsules and degenerate zero-radius capsules.
    if i%6==0: size=[0.,0.,0.]
    elif i%6==1: size=[4.,4.,4.]
    elif i%6==2: size=[15.,15.,36.]
    mid=vec(-30,30); half=[f(rng.uniform(1,25)),f(rng.uniform(1,25)),f(rng.uniform(1,50))]
    mn=[f(mid[k]-half[k]) for k in range(3)]; mx=[f(mid[k]+half[k]) for k in range(3)]
    start=vec(-100,100); end=vec(-100,100)
    if i%5==0: start=mid[:]
    if i%7==0: end=[f(mid[k]+rng.uniform(-5,5)) for k in range(3)]
    if i%11==0: start=[mid[0],mid[1],f(mid[2]+100)]; end=[mid[0],mid[1],f(mid[2]-100)]
    if i%13==0: start=[f(mid[0]-100),mid[1],mid[2]]; end=[f(mid[0]+100),mid[1],mid[2]]
    radius=min(size[0],size[2]); offset=f(size[2]-radius)
    delta=[f(end[k]-start[k]) for k in range(3)]
    lo=[f(min(start[k],end[k])-radius) for k in range(3)]; hi=[f(max(start[k],end[k])+radius) for k in range(3)]
    lo[2]=f(f(min(start[2],end[2])-offset)-radius); hi[2]=f(f(max(start[2],end[2])+offset)+radius)
    ds=f(f(f(delta[1]*delta[1])+f(delta[0]*delta[0]))+f(delta[2]*delta[2]))
    for off,v in [(0,delta),(0x40,size),(0x50,lo),(0x60,hi),(0x80,start),(0x90,end)]: image.wf(tw+off,*v)
    image.wf(tw+0xb4,ds); image.wf(tw+0xc0,radius,offset); image.w32(tw+0xd8,brush); image.w32(tw+0xdc,model)
    image.wf(model,*mn,*mx); contents=rng.choice([1,0x2000000,0x280e833]); image.w32(brush+12,contents)
    initial=rng.choice([1.,1.,.5,.1]); normal=vec(-1,1); initialflags=[rng.getrandbits(24),rng.getrandbits(24)]
    image.wf(trace,*normal); image.wf(trace+0x10,initial); image.w32(trace+0x14,initialflags[0]); image.w32(trace+0x18,initialflags[1])
    image.call(0x885810,[tw],{'eax':trace})
    result={'normal':image.rbits(trace,3),'fraction':image.r32(trace+0x10),'surface':image.r32(trace+0x14),'contents':image.r32(trace+0x18),
            'allsolid':image.read(trace+0x2a,1)[0],'startsolid':image.read(trace+0x2b,1)[0],'walkable':image.read(trace+0x2c,1)[0]}
    cases.append(dict(start=list(map(b,start)),end=list(map(b,end)),size=list(map(b,size)),mins=list(map(b,mn)),maxs=list(map(b,mx)),
                      contents=contents,initial=b(initial),normal=list(map(b,normal)),initialflags=initialflags,result=result))
output={'kind':'entity-capsule','image_sha256':hashlib.sha256(open(T6MP,'rb').read()).hexdigest(),'function':'00885810','cases':cases}
with gzip.open(sys.argv[1],'wt',encoding='utf-8') as out:json.dump(output,out,separators=(',',':'))
print('Native capsule cases:',len(cases),'hits:',sum(c['result']['fraction']!=c['initial'] for c in cases),
      'startsolid:',sum(c['result']['startsolid'] for c in cases),'allsolid:',sum(c['result']['allsolid'] for c in cases))
