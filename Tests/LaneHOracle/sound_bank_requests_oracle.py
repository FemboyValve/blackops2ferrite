"""Whole original client resident request construction/selection/comparison.
No code patches, callbacks or native stream APIs substituted.
"""
import hashlib,json,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage,T6MP

t=T6mpImage();bank=t.alloc(0x1300);destination=t.alloc(0x1000)
d={'ImageSha256':hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),'Construct':[], 'Select':[],'Compare':[]}
for count,identity in [(0,0),(15,88),(2047,0xffffffff)]:
 t.write(0x2eeafc8,bytes(2048*40));t.w32(0x2eeafc0,count);t.w32(0x2eeafc4,identity)
 args=[7,0x9f8a70f5,0x123400,256,destination,128,bank]
 t.call(0x582d50,args)
 d['Construct'].append(dict(InitialCount=count,InitialIdentity=identity,Arguments=args,
  Count=t.r32(0x2eeafc0),Identity=t.r32(0x2eeafc4),Row=t.read(0x2eeafc8+count*40,40).hex()))
for states in [[],[0],[1,2,0],[2,3,3,0],[3,2,3],[1,1,1]]:
 t.write(0x2eeafc8,bytes(2048*40));t.w32(0x2eeafc0,len(states))
 for i,s in enumerate(states):t.w32(0x2eeafc8+i*40+20,s)
 p=t.call(0x5bab90)
 d['Select'].append(dict(States=states,Selected=-1 if p==0 else (p-0x2eeafc8)//40))
a=t.alloc(40);b=t.alloc(40)
for sa,sb,fa,fb,oa,ob in [(3,2,0,0,0,0),(2,3,0,0,0,0),(3,3,7,8,0,0),(3,3,8,7,0,0),(3,3,7,7,100,200),(3,3,7,7,200,100),(3,3,7,7,100,100)]:
 t.write(a,bytes(40));t.write(b,bytes(40));t.w32(a+20,sa);t.w32(b+20,sb);t.w32(a,fa);t.w32(b,fb);t.w32(a+4,oa);t.w32(b+4,ob)
 result=t.call(0x622190,[a,b]);result=result if result<0x80000000 else result-0x100000000
 d['Compare'].append(dict(A=t.read(a,40).hex(),B=t.read(b,40).hex(),Result=result))
p=Path(__file__).resolve().parent/'Data'/'sound_bank_requests_client.json';p.write_text(json.dumps(d,indent=2)+'\n')
print('original client request transactions',sum(len(v) for v in [d['Construct'],d['Select'],d['Compare']]),'no hooks')
