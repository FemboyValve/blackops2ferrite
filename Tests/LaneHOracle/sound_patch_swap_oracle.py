"""Paired-client original metadata patch stores and database header swaps.
No callee substitutions; this does not execute the registration/OS-I/O graph.
"""
import hashlib,json,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage,T6MP
t=T6mpImage();d={'ImageSha256':hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),'Metadata':[],'Writes':[],'Swaps':[]}
asset=t.alloc(4096);seen=set()
for table in range(12):
 base=t.r32(0xd71398+table*4);count=t.r32(0xd713f8+table*4)
 fields=[]
 for field in range(count):
  q=base+field*32;name=t.r32(q);kind=t.r32(q+12);offset=t.r32(q+4)
  row=dict(Name=t.read(name,100).split(b'\0')[0].decode('latin1'),Offset=offset,Type=kind,
   Minimum=t.rf(q+16)[0],Maximum=t.rf(q+20)[0]);fields.append(row)
  if table>=10 or kind in seen:continue
  seen.add(kind)
  for value in [0,0x8000,0xffff,0xffffffff]:
   t.write(asset,bytes([0xa5])*4096);t.call(0x525f50,[table,asset,field,value])
   d['Writes'].append(dict(Table=table,Field=field,Type=kind,Value=value,Offset=offset,
     Before='a5a5a5a5',After=t.read(asset+offset,4).hex()))
 d['Metadata'].append(dict(Table=table,Count=count,Getter=t.r32(0xc881c4+table*4),Fields=fields))
for kind in [9,10,32]:
 size=t.call(0x5230c0,[kind]);clone=t.r32(0xd4b610+kind*4);assert clone==0
 a=t.alloc(size+16);b=t.alloc(size+16);fromasset=t.alloc(8);toasset=t.alloc(8)
 left=bytes((i*13+7)&255 for i in range(size));right=bytes((i*17+11)&255 for i in range(size))
 t.write(a,left+bytes([0xcc])*16);t.write(b,right+bytes([0xdd])*16)
 t.w32(fromasset,kind);t.w32(fromasset+4,a);t.w32(toasset,kind);t.w32(toasset+4,b)
 t.call(0x7fc790,regs={'esi':fromasset,'edi':toasset})
 assert t.read(a,size)==right and t.read(b,size)==left
 assert t.read(a+size,16)==bytes([0xcc])*16 and t.read(b+size,16)==bytes([0xdd])*16
 d['Swaps'].append(dict(Type=kind,Size=size,CloneHandler=clone,SourceAfterSha256=hashlib.sha256(t.read(a,size)).hexdigest(),
   TargetAfterSha256=hashlib.sha256(t.read(b,size)).hexdigest(),FullBytesSwapped=True,GuardsUnchanged=True))
# Actual duck-group lookup + patch stores, complete original callees.
globals=t.alloc(68);groups=t.alloc(72);duck=t.alloc(76);attenuation=t.alloc(128);filters=t.alloc(128)
t.w32(0x2e3d8a4,globals);t.w32(globals+28,2);t.w32(globals+32,groups)
t.w32(groups+32,123);t.w32(groups+36+32,456);t.w32(duck+64,attenuation);t.w32(duck+68,filters)
d['DuckWrites']=[]
for table in [10,11]:
 for group in [123,456,999]:
  for value in [0,0x80000000,0xffffffff]:
   t.write(attenuation,bytes([0xa5])*128);t.write(filters,bytes([0xa5])*128)
   t.call(0x44f380,[table,duck,0,group,value])
   d['DuckWrites'].append(dict(Table=table,Group=group,Value=value,
    Attenuation=t.rbits(attenuation,2),Filters=t.rbits(filters,2)))

p=Path(__file__).resolve().parent/'Data'/'sound_patch_swap_client.json';p.write_text(json.dumps(d,indent=2)+'\n')
print('original source patch stores',len(d['Writes']),'plus full header swaps',len(d['Swaps']),'plus duck-group patches',len(d['DuckWrites']),'complete unhooked transactions')
