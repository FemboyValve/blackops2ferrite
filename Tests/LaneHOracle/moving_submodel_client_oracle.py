"""Execute unchanged t6mp CM_TransformedBoxTrace and complete CM leaf brush path.

Scratch caller/map/TLS data are supplied. No source instruction or collision
callee is replaced. Output records the entire trace transaction, not just hits.
"""
import sys, os, struct, json
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, TEB
t=T6mpImage()
tls,block,values,thread=[t.alloc(128) for _ in range(4)]
t.w32(TEB+44,tls);t.w32(0x1337984,0);t.w32(tls,block)
t.w32(block+88,values);t.w32(values+12,thread)
t.w32(thread+4,t.alloc(128))
cm=0x2531d00
models,nodes,indices,brush=[t.alloc(256) for _ in range(4)]
t.w32(cm+144,2);t.w32(cm+148,models)
leaf=models+76+32
t.wf(leaf+12,-100,-100,-10);t.wf(leaf+24,100,100,0)
t.w32(leaf+4,1);t.w32(leaf+36,1)
t.w32(cm+8+24,2);t.w32(cm+8+28,nodes);t.w32(cm+8+60,brush)
t.write(cm+8+56,struct.pack('<H',2))
t.write(nodes+22,struct.pack('<h',2));t.w32(nodes+24,1);t.w32(nodes+28,indices)
t.write(indices,struct.pack('<2H',1,0))
for index in range(2):
 p=brush+index*96
 t.wf(p,-100,-100,-10);t.w32(p+12,1);t.wf(p+16,100,100,0)
 for side in range(6):t.w32(p+36+side*4,1);t.w32(p+60+side*4,0x123 if index==0 else 0x789)
result,start,end,mins,maxs,origin,angles=[t.alloc(128) for _ in range(7)]
cases=[]
for name,a,b,lo,hi,o,rot,fraction,normal,allsolid,startsolid in [
 ('floor',(2,2,10),(2,2,-10),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0),1,(.1,.2,.3),0,0),
 ('translated',(12,22,40),(12,22,20),(-1,-2,-3),(1,2,3),(10,20,30),(0,0,0),1,(.1,.2,.3),0,0),
 ('asymmetric',(1,-1,8),(1,-1,-12),(-2,-4,-6),(4,8,10),(0,0,0),(0,0,0),1,(.1,.2,.3),0,0),
 ('pitched',(10,2,0),(-10,2,0),(-1,-2,-3),(1,2,3),(0,0,0),(90,0,0),1,(.1,.2,.3),0,0),
 ('rolled',(2,-10,0),(2,10,0),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,90),1,(.1,.2,.3),0,0),
 ('retained-nearer',(2,2,10),(2,2,-10),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0),.2,(.1,.2,.3),0,0),
 ('escape',(2,2,-5),(2,2,10),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0),1,(.1,.2,.3),0,0),
 ('inside',(2,2,-5),(2,2,-4),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0),1,(.1,.2,.3),0,0),
 ('stationary',(2,2,-5),(2,2,-5),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0),1,(.1,.2,.3),0,0),
 ('stationary-rotated',(5,2,0),(5,2,0),(-1,-2,-3),(1,2,3),(0,0,0),(90,0,0),1,(.1,.2,.3),0,0),
 ('stationary-zero-fraction',(2,2,-5),(2,2,-5),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0),0,(.1,.2,.3),0,0),
 ('stationary-allsolid',(2,2,-5),(2,2,-5),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0),.2,(.1,.2,.3),1,0),
 ('point',(2,2,10),(2,2,-10),(0,0,0),(0,0,0),(0,0,0),(0,0,0),1,(.1,.2,.3),0,0),
]:
 t.write(result,b'\0'*64);t.wf(result,*normal);t.wf(result+16,fraction)
 t.w32(result+20,0x456);t.w32(result+24,0x789);t.w32(result+28,1)
 t.write(result+42,bytes([allsolid,startsolid,0]))
 before=t.read(result,64).hex()
 for p,v in [(start,a),(end,b),(mins,lo),(maxs,hi),(origin,o),(angles,rot)]:t.wf(p,*v)
 t.call(0x00481bb0,[result,start,end,mins,maxs,1,1,origin,angles])
 after=t.read(result,64).hex()
 cases.append(dict(name=name,start=a,end=b,mins=lo,maxs=hi,origin=o,angles=rot,before=before,after=after))
 print(name,'fraction',t.rf(result+16),'normal',t.rf(result,3),'flags',hex(t.r32(result+20)),hex(t.r32(result+24)),'solid',t.read(result+42,3).hex())
material,tree,partition,verts,tris,walk=[t.alloc(256) for _ in range(6)]
t.w32(leaf+4,0);t.w32(leaf+8,1);t.write(leaf+2,struct.pack('<H',2))
t.w32(cm+8+12,material)
for i,flags in [(0,0x456),(1,0x789)]:t.w32(material+i*12+8,1);t.w32(material+i*12+4,flags)
t.w32(cm+136,2);t.w32(cm+140,tree)
for i in range(2):
 p=tree+i*32;t.wf(p,5,5,0);t.wf(p+16,5,5,.1);t.write(p+12,struct.pack('<H',1 if i==0 else 0))
t.w32(cm+128,1);t.w32(cm+132,partition);t.write(partition,b'\x01')
t.w32(cm+108,3);t.w32(cm+112,verts);t.wf(verts,0,0,0,0,10,0,10,0,0)
t.w32(cm+116,1);t.w32(cm+120,tris);t.write(tris,struct.pack('<3H',0,1,2))
t.w32(cm+124,walk);t.w32(walk,7);t.call(0x00b4f7a0)
for name,a,b,lo,hi,o,rot in [
 ('terrain-face',(2,2,10),(2,2,-10),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0)),
 ('terrain-edge',(5,-.5,10),(5,-.5,-10),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0)),
 ('terrain-vertex',(-.5,-.5,10),(-.5,-.5,-10),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0)),
 ('terrain-pitched',(10,2,-2),(-10,2,-2),(-1,-2,-3),(1,2,3),(0,0,0),(90,0,0)),
 ('terrain-asymmetric',(1,-1,8),(1,-1,-12),(-2,-4,-6),(4,8,10),(0,0,0),(0,0,0)),
 ('terrain-point',(2,2,10),(2,2,-10),(0,0,0),(0,0,0),(0,0,0),(0,0,0)),
 ('terrain-stationary',(2,2,2.5),(2,2,2.5),(-1,-2,-3),(1,2,3),(0,0,0),(0,0,0)),
]:
 t.write(result,b'\0'*64);t.wf(result,.1,.2,.3);t.wf(result+16,1)
 t.w32(result+20,0x456);t.w32(result+24,0x789);t.w32(result+28,1)
 before=t.read(result,64).hex()
 for p,v in [(start,a),(end,b),(mins,lo),(maxs,hi),(origin,o),(angles,rot)]:t.wf(p,*v)
 t.call(0x00481bb0,[result,start,end,mins,maxs,1,1,origin,angles])
 cases.append(dict(name=name,start=a,end=b,mins=lo,maxs=hi,origin=o,angles=rot,before=before,after=t.read(result,64).hex()))
 print(name,'fraction',t.rf(result+16),'normal',t.rf(result,3),'flags',hex(t.r32(result+20)),hex(t.r32(result+24)),'solid',t.read(result+42,3).hex())
if len(sys.argv)>1:
 with open(sys.argv[1],'w') as f:json.dump(cases,f,indent=2)
print('Unchanged original transformed CM wrapper, core, leaf and brush transactions:',len(cases))
